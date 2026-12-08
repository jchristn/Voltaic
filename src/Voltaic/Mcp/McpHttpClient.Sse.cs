namespace Voltaic.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    public partial class McpHttpClient
    {
        /// <summary>
        /// Asynchronously starts the Server-Sent Events (SSE) connection to receive notifications from the server.
        /// A session must be established before calling this method.
        /// When using Streamable HTTP, this opens the GET side of the shared /mcp endpoint.
        /// </summary>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that represents the asynchronous operation. The task result is true if the SSE connection was established; otherwise, false.</returns>
        /// <exception cref="InvalidOperationException">Thrown when no session has been established.</exception>
        public async Task<bool> StartSseAsync(CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(SessionId))
                throw new InvalidOperationException("No session established. Call ConnectAsync or ConnectStreamableAsync first.");

            try
            {
                StopSse();

                _SseLastEventId = null;
                _SseRetryMs = null;
                _SseWanted = true;
                _SseTokenSource = new CancellationTokenSource();
                CancellationToken sseToken = _SseTokenSource.Token;
                _SseTask = VoltaicTraceContext.RunDetached(() => SseLoop(sseToken));

                // Give SSE connection a moment to establish
                await Task.Delay(100, token).ConfigureAwait(false);

                LogMessage("SSE connection started");
                return true;
            }
            catch (Exception ex)
            {
                LogMessage($"Failed to start SSE: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Stops the Server-Sent Events (SSE) connection.
        /// </summary>
        public void StopSse()
        {
            _SseWanted = false;
            CancellationTokenSource? source = _SseTokenSource;
            if (source != null && !source.IsCancellationRequested)
            {
                source.Cancel();
                LogMessage("SSE connection stopped");
            }

            _IsSseConnected = false;
        }

        private async Task SseLoop(CancellationToken token)
        {
            int consecutiveFailures = 0;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (String.IsNullOrEmpty(_EventsUrl) || String.IsNullOrEmpty(SessionId))
                    {
                        LogMessage("Cannot start SSE: missing URL or session ID");
                        return;
                    }

                    bool opened = false;
                    try
                    {
                        using HttpRequestMessage request = CreateStreamRequest(_SseLastEventId);
                        using HttpResponseMessage response = await _HttpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                        int status = (int)response.StatusCode;
                        if (status == 404 && _Streamable && !String.IsNullOrEmpty(SessionId))
                        {
                            // The session is gone: start a new one, which reopens the stream on it.
                            string? lost = SessionId;
                            LogMessage("SSE stream found the session gone; starting a new session");
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await RecoverSessionAsync(lost, CancellationToken.None).ConfigureAwait(false);
                                }
                                catch (Exception ex)
                                {
                                    LogMessage($"Could not start a new session: {ex.Message}");
                                }
                            });
                            return;
                        }

                        if (status >= 400 && status < 500)
                        {
                            // 405 (no GET stream) or another client error: retrying cannot help.
                            LogMessage($"SSE stream rejected with HTTP {status}; not reconnecting");
                            return;
                        }

                        response.EnsureSuccessStatusCode();
                        opened = true;
                        consecutiveFailures = 0;
                        _IsSseConnected = true;

                        using (Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
                        using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            SseEventReader events = new SseEventReader(reader, _SseLastEventId, () => _MaxMessageSize);
                            try
                            {
                                SseEvent? sseEvent;
                                while ((sseEvent = await events.ReadEventAsync(token).ConfigureAwait(false)) != null)
                                {
                                    _SseLastEventId = events.LastEventId;
                                    HandleStreamMessage(sseEvent.Data);
                                }
                            }
                            finally
                            {
                                _SseLastEventId = events.LastEventId;
                                if (events.RetryMs.HasValue) _SseRetryMs = events.RetryMs;
                            }
                        }

                        LogMessage("SSE stream closed by the server");
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        LogMessage($"SSE error: {ex.Message}");
                    }
                    finally
                    {
                        _IsSseConnected = false;
                    }

                    if (!AutoReconnectSse) return;
                    if (!opened && ++consecutiveFailures > _SseMaxReconnectAttempts)
                    {
                        LogMessage($"SSE reconnection abandoned after {consecutiveFailures - 1} attempts");
                        return;
                    }

                    await Task.Delay(_SseRetryMs ?? _SseReconnectDelayMs, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        // Reopens an interrupted POST response stream with GET and Last-Event-ID until the response arrives.
        private async Task<string> ResumeResponseStreamAsync(string lastEventId, int? retryMs, string requestIdJson, CancellationToken token)
        {
            for (int attempt = 1; attempt <= Math.Max(1, _SseMaxReconnectAttempts); attempt++)
            {
                await Task.Delay(retryMs ?? _SseReconnectDelayMs, token).ConfigureAwait(false);
                LogMessage($"Resuming response stream after event {lastEventId} (attempt {attempt})");

                try
                {
                    using HttpRequestMessage request = CreateStreamRequest(lastEventId);
                    using HttpResponseMessage response = await _HttpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    if ((int)response.StatusCode == 404 && _Streamable && !String.IsNullOrEmpty(SessionId))
                    {
                        LogMessage("Response stream resumption found the session gone");
                        throw McpProtocolException.SessionNotFound();
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        LogMessage($"Response stream resumption rejected with HTTP {(int)response.StatusCode}");
                        return String.Empty;
                    }

                    using (Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        SseEventReader events = new SseEventReader(reader, lastEventId, () => _MaxMessageSize);
                        try
                        {
                            SseEvent? sseEvent;
                            while ((sseEvent = await events.ReadEventAsync(token).ConfigureAwait(false)) != null)
                            {
                                string? result = HandleStreamedMessage(sseEvent.Data, requestIdJson);
                                if (result != null) return result;
                            }
                        }
                        finally
                        {
                            lastEventId = events.LastEventId ?? lastEventId;
                            retryMs = events.RetryMs ?? retryMs;
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException || ex is HttpRequestException)
                {
                    LogMessage($"Response stream resumption failed: {ex.Message}");
                }
            }

            return String.Empty;
        }

        private string? HandleStreamedMessage(string payload, string requestIdJson)
        {
            if (String.IsNullOrWhiteSpace(payload)) return null;

            try
            {
                using (JsonDocument document = JsonDocument.Parse(payload, JsonLimits.Document))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return null;

                    bool hasId = root.TryGetProperty("id", out JsonElement id) && id.ValueKind != JsonValueKind.Null;
                    bool hasMethod = root.TryGetProperty("method", out JsonElement _);
                    if (hasMethod)
                    {
                        HandleStreamMessage(payload);
                        return null;
                    }

                    if (hasId && StringComparer.Ordinal.Equals(id.GetRawText(), requestIdJson))
                    {
                        return payload;
                    }
                }
            }
            catch (JsonException)
            {
                LogMessage($"Ignoring a malformed SSE event: {payload}");
            }

            return null;
        }

        // Routes a message that arrived on an SSE stream: server requests are answered, notifications are raised.
        // Empty events (such as a priming event that only carries an event ID) are skipped.
        private void HandleStreamMessage(string payload)
        {
            if (String.IsNullOrWhiteSpace(payload)) return;

            JsonRpcRequest? serverRequest = ClientRequestDispatcher.ParseRequest(payload);
            if (serverRequest != null)
            {
                if (_Stateless)
                {
                    LogMessage($"Ignoring a server request on a stateless stream (2026-07-28 servers must use input requests instead): {payload}");
                    return;
                }

                LogMessage($"Received server request: {payload}");
                _RequestDispatcher.Reserve(serverRequest.Id);
                    _ = Task.Run(() => AnswerServerRequestAsync(serverRequest));
                return;
            }

            ProcessNotification(payload);
        }

        // Answers a server request by POSTing the JSON-RPC response to the endpoint on the same session.
        private async Task AnswerServerRequestAsync(JsonRpcRequest request)
        {
            CancellationToken token = _ServerRequestTokenSource.Token;
            try
            {
                JsonRpcResponse? response = await _RequestDispatcher.DispatchAsync(request, token).ConfigureAwait(false);
                if (response == null) return;
                string responseJson = VoltaicJsonSerializer.Serialize(response);
                using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    cts.CancelAfter(_RequestTimeoutMs);
                    string? sentSessionId = SessionId;
                    using HttpRequestMessage post = CreatePostRequest(responseJson);
                    using HttpResponseMessage reply = await _HttpClient!.SendAsync(post, cts.Token).ConfigureAwait(false);
                    LogMessage($"Answered server request {request.Method} (HTTP {(int)reply.StatusCode}): {responseJson}");
                    if ((int)reply.StatusCode == 404 && _Streamable && !String.IsNullOrEmpty(sentSessionId))
                    {
                        // The answer belonged to a session that no longer exists; start a new one.
                        await RecoverSessionAsync(sentSessionId, token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"Could not answer server request {request.Method}: {ex.Message}");
            }
        }

        private HttpRequestMessage CreateStreamRequest(string? lastEventId)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, _EventsUrl);
            if (!String.IsNullOrEmpty(SessionId)) request.Headers.Add(McpProtocol.SessionIdHeader, SessionId);
            request.Headers.Add(McpProtocol.ProtocolVersionHeader, _ProtocolVersion);
            request.Headers.Accept.ParseAdd("text/event-stream");
            if (!String.IsNullOrEmpty(lastEventId)) request.Headers.TryAddWithoutValidation("Last-Event-ID", lastEventId);
            return request;
        }

        // Delivers the latest progress update the rate limit held back for a request, before its response is returned.
        private void RaiseHeldProgress(object? parameters)
        {
            JsonRpcRequest? held = _ProgressTracker.TakePending(parameters);
            EventHandler<JsonRpcRequest>? handlers = NotificationReceived;
            if (held == null || handlers == null) return;
            foreach (Delegate handler in handlers.GetInvocationList())
            {
                try
                {
                    ((EventHandler<JsonRpcRequest>)handler)(this, held);
                }
                catch (Exception ex)
                {
                    LogMessage($"Error in NotificationReceived handler: {ex.Message}");
                }
            }
        }

        private void ProcessNotification(string data)
        {
            try
            {
                LogMessage($"Received notification: {data}");

                JsonRpcRequest? notification = VoltaicJsonSerializer.Deserialize<JsonRpcRequest>(data, JsonLimits.Serializer);
                if (notification != null)
                {
                    // A cancellation of a request the server sent stops its handler; the notification is still raised.
                    _RequestDispatcher.TryHandleCancellation(notification);

                    // Progress reaches the application only for a request in flight, at a bounded rate.
                    if (!_ProgressTracker.Accept(notification))
                    {
                        LogMessage("Dropped a progress notification for an unknown progress token, or above the progress rate limit");
                        return;
                    }

                    // Invoke each handler individually to ensure exception isolation
                    if (NotificationReceived != null)
                    {
                        foreach (Delegate handler in NotificationReceived.GetInvocationList())
                        {
                            try
                            {
                                ((EventHandler<JsonRpcRequest>)handler)(this, notification);
                            }
                            catch (Exception ex)
                            {
                                LogMessage($"Error in NotificationReceived handler: {ex.Message}");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"Error processing notification: {ex.Message}");
            }
        }
    }
}
