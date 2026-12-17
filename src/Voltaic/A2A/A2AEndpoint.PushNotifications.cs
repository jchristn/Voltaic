namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    public sealed partial class A2AEndpoint
    {
        private async Task RegisterMessagePushConfigAsync(A2ARequestContext context, CancellationToken token)
        {
            PushNotificationConfig? pushConfig = context.Configuration?.PushNotificationConfig;
            if (pushConfig == null) return;

            EnsurePushNotificationsSupported(context.AgentCall!);
            await StorePushConfigAsync(context.AgentCall!, context.TaskId, pushConfig.Id ?? Guid.NewGuid().ToString("N"), pushConfig, token).ConfigureAwait(false);
        }

        private async Task<TaskPushNotificationConfig> StorePushConfigAsync(A2AAgentCall call, string taskId, string configId, PushNotificationConfig? pushConfig, CancellationToken token)
        {
            if (pushConfig == null || String.IsNullOrWhiteSpace(pushConfig.Url)) throw A2AProtocolException.InvalidParams("A push notification configuration requires a url.");
            ValidateWebhookUrl(pushConfig.Url);

            TaskPushNotificationConfig config = new TaskPushNotificationConfig
            {
                Id = configId,
                TaskId = taskId,
                Tenant = call.Context.Tenant.Length == 0 ? null : call.Context.Tenant,
                PushNotificationConfig = pushConfig
            };
            await call.Agent.PushConfigStore.SaveAsync(config, call.Context, token).ConfigureAwait(false);
            return config;
        }

        private void ValidateWebhookUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            {
                VoltaicInstruments.PushUrlRejected("invalid_url");
                throw A2AProtocolException.InvalidParams("The push notification url must be an absolute URL.");
            }

            Func<Uri, bool>? validator = PushNotificationUrlValidator;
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

            if (!_PushNotificationAddressPolicy.IsAllowed(uri, out string? reason))
            {
                VoltaicInstruments.PushUrlRejected("address_policy");
                throw A2AProtocolException.InvalidParams("The push notification url is not allowed. " + reason);
            }
        }

        // Runs while the caller holds the task's gate, so deliveries are queued in the order the events were saved. The store
        // may fail or be slow; it never fails the task.
        private async Task QueuePushNotificationsAsync(A2AAgentCall call, string taskId, StreamResponse response)
        {
            if (call.Agent.Card.Capabilities?.PushNotifications != true || _ShutdownToken.IsCancellationRequested) return;

            IReadOnlyList<TaskPushNotificationConfig> configs;
            try
            {
                configs = await call.Agent.PushConfigStore.ListAsync(taskId, call.Context, _ShutdownToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogMessage($"The push notification configurations of task {taskId} could not be read, so an event was not delivered: {ex.Message}");
                return;
            }

            if (configs == null || configs.Count == 0) return;
            byte[] payload = Encode(response);

            // The delivery continues the trace of the event that queued it (a background hand-off), and its time in the
            // queue is the "queued" stage.
            ActivityContext origin = Activity.Current?.Context ?? default;
            foreach (TaskPushNotificationConfig config in configs)
            {
                // Deliveries to one webhook are sent in order: each waits for the previous one to finish.
                string key = call.TaskKey(taskId) + "\n" + config.Id;
                string deliveryId = Guid.NewGuid().ToString("N");
                long queuedAt = Stopwatch.GetTimestamp();
                VoltaicInstruments.PushPending(1);
                lock (_PushLock)
                {
                    Task previous = _PushTails.TryGetValue(key, out Task? tail) ? tail : Task.CompletedTask;
                    Task delivery = previous.ContinueWith(
                        _ => DeliverPushNotificationTracedAsync(call.Agent.Id, config, deliveryId, payload, origin, queuedAt),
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

        private async Task DeliverPushNotificationTracedAsync(string agentId, TaskPushNotificationConfig config, string deliveryId, byte[] payload, ActivityContext origin, long queuedAt)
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
                outcome = await DeliverPushNotificationAsync(agentId, config, deliveryId, payload).ConfigureAwait(false);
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
        private async Task<string> DeliverPushNotificationAsync(string agentId, TaskPushNotificationConfig config, string deliveryId, byte[] payload)
        {
            if (!Uri.TryCreate(config.PushNotificationConfig?.Url, UriKind.Absolute, out Uri? uri)) return VoltaicTelemetryNames.OutcomeError;

            int attempts = _PushNotificationMaxAttempts;
            for (int attempt = 1; attempt <= attempts; attempt++)
            {
                if (_ShutdownToken.IsCancellationRequested) return VoltaicTelemetryNames.OutcomeCancelled;

                long attemptStart = Stopwatch.GetTimestamp();
                int? status = null;
                string? error = null;
                using (Activity? attemptSpan = VoltaicOperation.StartSpan(VoltaicTelemetryNames.SpanA2APushAttempt, ActivityKind.Client))
                {
                    if (attemptSpan != null && attemptSpan.IsAllDataRequested)
                    {
                        attemptSpan.SetTag(VoltaicTelemetryNames.AttrServerAddress, uri.Host);
                        attemptSpan.SetTag(VoltaicTelemetryNames.AttrAttempt, attempt);
                    }

                    bool hooking = false;
                    try
                    {
                        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(_ShutdownToken);
                        timeout.CancelAfter(_PushNotificationTimeoutMs);
                        using HttpRequestMessage request = CreatePushRequest(uri, config.PushNotificationConfig!, deliveryId, payload);
                        VoltaicTraceContext.Inject(request, attemptSpan);

                        Func<A2APushNotificationRequest, CancellationToken, Task>? hook = PushNotificationRequestHook;
                        if (hook != null)
                        {
                            hooking = true;
                            await hook(new A2APushNotificationRequest(deliveryId, attempt, agentId, config, uri, payload, request.Headers), timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                            hooking = false;
                        }

                        using HttpResponseMessage response = await _PushClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
                        status = (int)response.StatusCode;
                        attemptSpan?.SetTag(VoltaicTelemetryNames.AttrHttpStatusCode, status);
                        if (response.IsSuccessStatusCode)
                        {
                            VoltaicInstruments.PushAttempt(VoltaicTelemetryNames.OutcomeSuccess, null, VoltaicInstruments.SecondsSince(attemptStart));
                            attemptSpan?.SetStatus(ActivityStatusCode.Ok);
                        }
                        else
                        {
                            error = "http_error";
                            VoltaicInstruments.PushAttempt("http_error", VoltaicInstruments.CodeLabel(status.Value), VoltaicInstruments.SecondsSince(attemptStart));
                            attemptSpan?.SetStatus(ActivityStatusCode.Error, VoltaicInstruments.CodeLabel(status.Value));
                            LogMessage($"Push notification to {uri.GetLeftPart(UriPartial.Path)} for task {config.TaskId} returned HTTP {status} (attempt {attempt} of {attempts})");
                        }
                    }
                    catch (Exception ex) when (!_ShutdownToken.IsCancellationRequested)
                    {
                        bool refused = OutboundAddressPolicy.IsRefusal(ex);
                        if (refused) VoltaicInstruments.PushUrlRejected("address_policy");
                        error = hooking ? "hook" : refused ? "address_refused" : ex is OperationCanceledException ? "timeout" : "connection";
                        string type = hooking ? "hook" : ex is OperationCanceledException ? "timeout" : ex.GetType().Name;
                        VoltaicInstruments.PushAttempt("exception", type, VoltaicInstruments.SecondsSince(attemptStart));
                        attemptSpan?.SetStatus(ActivityStatusCode.Error, type);
                        VoltaicOperation.RecordException(attemptSpan, ex);
                        LogMessage($"Push notification to {uri.GetLeftPart(UriPartial.Path)} for task {config.TaskId} failed: {(ex.InnerException ?? ex).Message} (attempt {attempt} of {attempts})");
                    }
                    catch
                    {
                        error = "canceled";
                    }
                }

                RaisePushAttempted(agentId, config, deliveryId, attempt, Stopwatch.GetElapsedTime(attemptStart), status, error, error != null && error != "canceled" && attempt < attempts);
                if (error == null) return VoltaicTelemetryNames.OutcomeSuccess;
                if (error == "canceled") return VoltaicTelemetryNames.OutcomeCancelled;

                if (attempt < attempts)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt - 1)), _ShutdownToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return VoltaicTelemetryNames.OutcomeCancelled;
                    }
                }
            }

            return VoltaicTelemetryNames.OutcomeError;
        }

        private static HttpRequestMessage CreatePushRequest(Uri uri, PushNotificationConfig target, string deliveryId, byte[] payload)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new ByteArrayContent(payload) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/a2a+json") { CharSet = "utf-8" };
            request.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, A2AProtocol.ProtocolVersion);
            request.Headers.TryAddWithoutValidation(A2AProtocol.NotificationIdHeader, deliveryId);

            AuthenticationInfo? authentication = target.Authentication;
            if (authentication != null && !String.IsNullOrEmpty(authentication.Credentials))
            {
                string scheme = String.IsNullOrWhiteSpace(authentication.Scheme) ? "Bearer" : authentication.Scheme;
                request.Headers.TryAddWithoutValidation("Authorization", $"{scheme} {authentication.Credentials}");
            }

            if (!String.IsNullOrEmpty(target.Token)) request.Headers.TryAddWithoutValidation(A2AProtocol.NotificationTokenHeader, target.Token);
            return request;
        }

        private void RaisePushAttempted(string agentId, TaskPushNotificationConfig config, string deliveryId, int attempt, TimeSpan duration, int? status, string? error, bool willRetry)
        {
            EventHandler<A2APushNotificationAttemptedEventArgs>? handler = PushNotificationAttempted;
            if (handler == null) return;
            try
            {
                handler(this, new A2APushNotificationAttemptedEventArgs
                {
                    DeliveryId = deliveryId,
                    AgentId = agentId,
                    TaskId = config.TaskId,
                    ConfigurationId = config.Id,
                    Attempt = attempt,
                    Duration = duration,
                    Succeeded = error == null,
                    StatusCode = status,
                    Error = error,
                    WillRetry = willRetry
                });
            }
            catch (Exception ex)
            {
                LogMessage($"A PushNotificationAttempted handler failed: {ex.Message}");
            }
        }

        private static void EnsurePushNotificationsSupported(A2AAgentCall call)
        {
            if (call.Agent.Card.Capabilities.PushNotifications != true) throw new A2AProtocolException(A2AErrorCode.PushNotificationNotSupported, "Push notifications are not supported.");
        }
    }
}
