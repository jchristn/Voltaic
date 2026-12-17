namespace Voltaic.A2A
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    public sealed partial class A2AHttpServer
    {
        private void RegisterMessagePushConfig(A2ARequestContext context)
        {
            PushNotificationConfig? pushConfig = context.Configuration?.PushNotificationConfig;
            if (pushConfig == null) return;

            EnsurePushNotificationsSupported();
            StorePushConfig(context.TaskId, pushConfig.Id ?? Guid.NewGuid().ToString("N"), context.SendMessageRequest?.Tenant, pushConfig);
        }

        private TaskPushNotificationConfig StorePushConfig(string taskId, string configId, string? tenant, PushNotificationConfig? pushConfig)
        {
            if (pushConfig == null || String.IsNullOrWhiteSpace(pushConfig.Url)) throw A2AProtocolException.InvalidParams("A push notification configuration requires a url.");
            ValidateWebhookUrl(pushConfig.Url);

            TaskPushNotificationConfig config = new TaskPushNotificationConfig
            {
                Id = configId,
                TaskId = taskId,
                Tenant = tenant,
                PushNotificationConfig = pushConfig
            };
            _PushConfigs.GetOrAdd(taskId, _ => new ConcurrentDictionary<string, TaskPushNotificationConfig>(StringComparer.Ordinal))[configId] = config;
            return config;
        }

        private void ValidateWebhookUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            {
                VoltaicInstruments.PushUrlRejected("invalid_url");
                throw A2AProtocolException.InvalidParams("The push notification url must be an absolute URL.");
            }

            Func<Uri, bool>? validator = _PushNotificationUrlValidator;
            if (validator != null)
            {
                bool allowed;
                try
                {
                    allowed = validator(uri);
                }
                catch
                {
                    allowed = false;
                }

                if (!allowed)
                {
                    VoltaicInstruments.PushUrlRejected("validator");
                    throw A2AProtocolException.InvalidParams("The push notification url is not allowed by this server.");
                }

                return;
            }

            string? reason = A2AWebhookAddressPolicy.ValidateUrl(uri);
            if (reason != null)
            {
                VoltaicInstruments.PushUrlRejected("address_policy");
                throw A2AProtocolException.InvalidParams(reason);
            }
        }

        private void QueuePushNotifications(string taskId, StreamResponse response)
        {
            if (!_PushConfigs.TryGetValue(taskId, out ConcurrentDictionary<string, TaskPushNotificationConfig>? configs) || configs.IsEmpty)
            {
                return;
            }

            string payload = VoltaicJsonSerializer.Serialize(response, A2AJson.DefaultOptions);

            // The delivery continues the trace of the event that queued it (a background hand-off), and its time in the
            // queue is the "queued" stage.
            ActivityContext origin = Activity.Current?.Context ?? default;
            foreach (TaskPushNotificationConfig config in configs.Values)
            {
                // Deliveries to one webhook are sent in order: each waits for the previous one to finish.
                string key = taskId + "\n" + config.Id;
                long queuedAt = Stopwatch.GetTimestamp();
                VoltaicInstruments.PushPending(1);
                lock (_PushLock)
                {
                    Task previous = _PushTails.TryGetValue(key, out Task? tail) ? tail : Task.CompletedTask;
                    Task delivery = previous.ContinueWith(
                        _ => DeliverPushNotificationTracedAsync(config, payload, origin, queuedAt),
                        CancellationToken.None,
                        TaskContinuationOptions.None,
                        TaskScheduler.Default).Unwrap();
                    _PushTails[key] = delivery;
                    _ = delivery.ContinueWith(
                        _ => ReleasePushTail(key, delivery),
                        CancellationToken.None,
                        TaskContinuationOptions.None,
                        TaskScheduler.Default);
                }
            }
        }

        // Forgets a webhook's delivery chain once its last delivery is done, unless another was queued meanwhile.
        private void ReleasePushTail(string key, Task delivery)
        {
            lock (_PushLock)
            {
                if (_PushTails.TryGetValue(key, out Task? tail) && ReferenceEquals(tail, delivery)) _PushTails.Remove(key);
            }
        }

        private async Task DeliverPushNotificationTracedAsync(TaskPushNotificationConfig config, string payload, ActivityContext origin, long queuedAt)
        {
            VoltaicInstruments.PushStage("queued", VoltaicInstruments.SecondsSince(queuedAt));
            long started = Stopwatch.GetTimestamp();
            Activity? deliver = null;
            if (VoltaicTelemetry.Enabled && VoltaicInstruments.Source.HasListeners())
            {
                // A delivery runs on a continuation; it never inherits whatever span is current there.
                Activity.Current = null;
                deliver = VoltaicOperation.StartSpan(VoltaicTelemetryNames.SpanA2APushDeliver, ActivityKind.Consumer, origin);
                if (deliver != null && deliver.IsAllDataRequested) deliver.SetTag(VoltaicTelemetryNames.AttrA2ATaskId, config.TaskId);
            }

            string outcome = VoltaicTelemetryNames.OutcomeError;
            try
            {
                outcome = await DeliverPushNotificationAsync(config, payload).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                VoltaicOperation.RecordException(deliver, ex);
                throw;
            }
            finally
            {
                VoltaicInstruments.PushPending(-1);
                VoltaicInstruments.PushStage("deliver", VoltaicInstruments.SecondsSince(started));
                VoltaicInstruments.PushDelivery(outcome);
                if (deliver != null)
                {
                    if (outcome != VoltaicTelemetryNames.OutcomeSuccess) deliver.SetStatus(ActivityStatusCode.Error, outcome);
                    if (deliver.IsAllDataRequested) deliver.SetTag(VoltaicTelemetryNames.AttrOutcome, outcome);
                    deliver.Dispose();
                }
            }
        }

        // Delivers one push notification with retries; returns the telemetry outcome (success, error, cancelled).
        private async Task<string> DeliverPushNotificationAsync(TaskPushNotificationConfig config, string payload)
        {
            PushNotificationConfig target = config.PushNotificationConfig;
            if (!Uri.TryCreate(target.Url, UriKind.Absolute, out Uri? uri)) return VoltaicTelemetryNames.OutcomeError;

            for (int attempt = 1; attempt <= _PushNotificationMaxAttempts; attempt++)
            {
                if (_PushShutdown.IsCancellationRequested) return VoltaicTelemetryNames.OutcomeCancelled;

                long attemptStart = Stopwatch.GetTimestamp();
                Activity? attemptSpan = VoltaicOperation.StartSpan(VoltaicTelemetryNames.SpanA2APushAttempt, ActivityKind.Client);
                if (attemptSpan != null && attemptSpan.IsAllDataRequested)
                {
                    attemptSpan.SetTag(VoltaicTelemetryNames.AttrServerAddress, uri.Host);
                    attemptSpan.SetTag(VoltaicTelemetryNames.AttrAttempt, attempt);
                }

                try
                {
                    using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(_PushShutdown.Token);
                    timeout.CancelAfter(_PushNotificationTimeoutMs);

                    using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, uri)
                    {
                        Content = new StringContent(payload, Encoding.UTF8, "application/a2a+json")
                    };
                    request.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, A2AProtocol.ProtocolVersion);

                    AuthenticationInfo? authentication = target.Authentication;
                    if (authentication != null && !String.IsNullOrEmpty(authentication.Credentials))
                    {
                        string scheme = String.IsNullOrWhiteSpace(authentication.Scheme) ? "Bearer" : authentication.Scheme;
                        request.Headers.TryAddWithoutValidation("Authorization", $"{scheme} {authentication.Credentials}");
                    }

                    if (!String.IsNullOrEmpty(target.Token))
                    {
                        request.Headers.TryAddWithoutValidation(A2AProtocol.NotificationTokenHeader, target.Token);
                    }

                    VoltaicTraceContext.Inject(request, attemptSpan);
                    using HttpResponseMessage response = await _PushClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
                    int status = (int)response.StatusCode;
                    attemptSpan?.SetTag(VoltaicTelemetryNames.AttrHttpStatusCode, status);
                    if (response.IsSuccessStatusCode)
                    {
                        VoltaicInstruments.PushAttempt(VoltaicTelemetryNames.OutcomeSuccess, null, VoltaicInstruments.SecondsSince(attemptStart));
                        attemptSpan?.SetStatus(ActivityStatusCode.Ok);
                        return VoltaicTelemetryNames.OutcomeSuccess;
                    }

                    VoltaicInstruments.PushAttempt("http_error", VoltaicInstruments.CodeLabel(status), VoltaicInstruments.SecondsSince(attemptStart));
                    attemptSpan?.SetStatus(ActivityStatusCode.Error, VoltaicInstruments.CodeLabel(status));
                    LogMessage($"Push notification to {uri.GetLeftPart(UriPartial.Path)} for task {config.TaskId} returned HTTP {(int)response.StatusCode} (attempt {attempt} of {_PushNotificationMaxAttempts})");
                }
                catch (Exception ex) when (!_PushShutdown.IsCancellationRequested)
                {
                    VoltaicInstruments.PushAttempt("exception", ex is OperationCanceledException ? "timeout" : ex.GetType().Name, VoltaicInstruments.SecondsSince(attemptStart));
                    attemptSpan?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
                    VoltaicOperation.RecordException(attemptSpan, ex);
                    LogMessage($"Push notification to {uri.GetLeftPart(UriPartial.Path)} for task {config.TaskId} failed: {ex.Message} (attempt {attempt} of {_PushNotificationMaxAttempts})");
                }
                catch
                {
                    return VoltaicTelemetryNames.OutcomeCancelled;
                }
                finally
                {
                    attemptSpan?.Dispose();
                }

                if (attempt < _PushNotificationMaxAttempts)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt - 1)), _PushShutdown.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return VoltaicTelemetryNames.OutcomeCancelled;
                    }
                }
            }

            return VoltaicTelemetryNames.OutcomeError;
        }

        private async ValueTask<Stream> ConnectToWebhookAsync(SocketsHttpConnectionContext context, CancellationToken token)
        {
            // Resolve and connect here so the address actually used is the one that was checked, which defeats
            // DNS rebinding. A custom validator replaces the built-in address policy entirely.
            bool enforcePolicy = _PushNotificationUrlValidator == null;
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token).ConfigureAwait(false);
            List<IPAddress> candidates = addresses.Where(address => !enforcePolicy || A2AWebhookAddressPolicy.IsPublic(address)).ToList();
            if (candidates.Count == 0)
            {
                VoltaicInstruments.PushUrlRejected("address_policy");
                throw new HttpRequestException($"Webhook host '{context.DnsEndPoint.Host}' resolves only to addresses this server does not call (loopback, private, or link-local).");
            }

            Exception? last = null;
            foreach (IPAddress address in candidates)
            {
                Socket socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (Exception ex)
                {
                    socket.Dispose();
                    last = ex;
                }
            }

            throw new HttpRequestException($"Could not connect to webhook host '{context.DnsEndPoint.Host}'.", last);
        }

        private void EnsurePushNotificationsSupported()
        {
            if (AgentCard.Capabilities.PushNotifications != true)
            {
                throw new A2AProtocolException(A2AErrorCode.PushNotificationNotSupported, "Push notifications are not supported.");
            }
        }
    }
}
