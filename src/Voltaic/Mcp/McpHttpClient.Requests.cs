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
        /// Asynchronously invokes a remote method and returns the result as the specified type. When a request that
        /// carried a session gets HTTP 404 (the session expired or was terminated), the client starts a new session with
        /// <c>initialize</c> and retries once, as the Streamable HTTP transport requires. A call that times out or is
        /// cancelled sends <c>notifications/cancelled</c>.
        /// </summary>
        /// <typeparam name="T">The type to deserialize the result into.</typeparam>
        /// <param name="method">The name of the method to invoke.</param>
        /// <param name="parameters">The parameters to pass to the method. Can be null.</param>
        /// <param name="timeoutMs">The timeout in milliseconds to wait for a response. Default is the value of RequestTimeoutMs property.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains the method result.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the client has not been initialized.</exception>
        /// <exception cref="Exception">Thrown when the remote method returns an error.</exception>
        public async Task<T> CallAsync<T>(string method, object? parameters = null, int timeoutMs = 0, CancellationToken token = default)
        {
            JsonRpcResponse response = await CallAsync(method, parameters, timeoutMs, token).ConfigureAwait(false);
            if (response.Error != null)
            {
                throw new Exception($"RPC Error {response.Error.Code}: {response.Error.Message}");
            }

            if (response.Result == null)
            {
                return default(T)!;
            }

            return VoltaicJsonSerializer.Deserialize<T>(VoltaicJsonSerializer.Serialize(response.Result))!;
        }

        /// <summary>
        /// Sends the MCP <c>ping</c> request and completes when the server answers with any successful result.
        /// Voltaic 2.x servers and other specification-conformant servers answer with an empty object
        /// (<c>{}</c>); Voltaic 1.x servers answered with the string <c>"pong"</c>. Both are accepted, so use
        /// this method rather than <c>CallAsync&lt;string&gt;("ping")</c> to check connectivity.
        /// </summary>
        /// <param name="timeoutMs">The timeout in milliseconds to wait for a response. Zero (the default) uses <see cref="RequestTimeoutMs"/>.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the server has answered the ping.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the client has not been initialized, or when the server answers the ping with a JSON-RPC error.</exception>
        /// <exception cref="HttpRequestException">Thrown when the HTTP request fails.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the operation is cancelled or times out.</exception>
        public async Task PingAsync(int timeoutMs = 0, CancellationToken token = default)
        {
            JsonRpcResponse response = await CallAsync("ping", null, timeoutMs, token).ConfigureAwait(false);
            if (response.Error != null)
            {
                throw new InvalidOperationException($"Ping failed with RPC error {response.Error.Code}: {response.Error.Message}");
            }
        }

        /// <summary>
        /// Asynchronously invokes a remote method and returns the raw JSON-RPC response. A 404 on a session request
        /// starts a new session and retries once; a call that times out or is cancelled sends
        /// <c>notifications/cancelled</c>.
        /// </summary>
        /// <param name="method">The name of the method to invoke.</param>
        /// <param name="parameters">The parameters to pass to the method. Can be null.</param>
        /// <param name="timeoutMs">The timeout in milliseconds to wait for a response. Default is the value of RequestTimeoutMs property.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains the JSON-RPC response.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the client has not been initialized.</exception>
        /// <exception cref="Exception">Thrown when the HTTP response body cannot be parsed as JSON-RPC.</exception>
        public Task<JsonRpcResponse> CallAsync(string method, object? parameters = null, int timeoutMs = 0, CancellationToken token = default)
        {
            return CallCoreAsync(method, parameters, timeoutMs, token);
        }

        /// <summary>
        /// Opens a <c>subscriptions/listen</c> stream (2026-07-28 subscribe and notify; stateless mode only) and keeps it
        /// open until <paramref name="token"/> is cancelled or the server ends it. The server's
        /// <c>notifications/subscriptions/acknowledged</c> (the types it agreed to send) and every notification on the
        /// stream are raised through <see cref="NotificationReceived"/>, each carrying the subscription ID in
        /// <c>params._meta["io.modelcontextprotocol/subscriptionId"]</c>. Cancelling the token closes the stream, which
        /// ends the subscription.
        /// </summary>
        /// <param name="filter">The notification types to receive. Must not be null.</param>
        /// <param name="token">Cancels the subscription.</param>
        /// <returns>The server's response when it ended the subscription gracefully (for example when it stops).</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="filter"/> is null.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the client is not in stateless mode (see <see cref="ConnectStatelessAsync"/>).</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> ends the subscription.</exception>
        public Task<JsonRpcResponse> ListenAsync(McpSubscriptionFilter filter, CancellationToken token = default)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            if (!_Stateless) throw new InvalidOperationException("subscriptions/listen exists only in protocol version 2026-07-28; connect with ConnectStatelessAsync first.");
            Dictionary<string, object?> parameters = new Dictionary<string, object?>(StringComparer.Ordinal) { { "notifications", filter } };
            return SendStatelessAsync("subscriptions/listen", parameters, null, Timeout.Infinite, token);
        }

        private Task<JsonRpcResponse> CallCoreAsync(string method, object? parameters, int timeoutMs, CancellationToken token)
        {
            // In stateless mode (2026-07-28) every request carries its own _meta and routing headers.
            if (_Stateless) return SendStatelessAsync(method, ToParameterMap(parameters), null, timeoutMs, token);
            return ExchangeAsync(method, parameters, timeoutMs, token);
        }

        // Converts request parameters to the field map stateless requests use; MCP params are always an object.
        private static IReadOnlyDictionary<string, object?>? ToParameterMap(object? parameters)
        {
            if (parameters == null) return null;
            if (parameters is IReadOnlyDictionary<string, object?> map) return map;
            JsonElement element = parameters is JsonElement json ? json : VoltaicJsonSerializer.SerializeToElement(parameters);
            if (element.ValueKind != JsonValueKind.Object) throw new ArgumentException("MCP request parameters must be a JSON object.", nameof(parameters));
            Dictionary<string, object?> fields = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject()) fields[property.Name] = property.Value.Clone();
            return fields;
        }

        private async Task<JsonRpcResponse> ExchangeAsync(string method, object? parameters, int timeoutMs, CancellationToken token)
        {
            using VoltaicOperation? operation = VoltaicOperation.StartClientCall(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, method);
            _ProgressTracker.Track(parameters);
            try
            {
                JsonRpcResponse response = await ExchangeCoreAsync(method, parameters, timeoutMs, token).ConfigureAwait(false);
                RecordResponse(operation, response);
                RaiseHeldProgress(parameters);
                return response;
            }
            catch (Exception ex)
            {
                operation?.FailCall(ex, token);
                throw;
            }
            finally
            {
                _ProgressTracker.Untrack(parameters);
            }
        }

        private async Task<JsonRpcResponse> ExchangeCoreAsync(string method, object? parameters, int timeoutMs, CancellationToken token)
        {
            if (_HttpClient == null || String.IsNullOrEmpty(_RpcUrl))
                throw new InvalidOperationException("Client not initialized. Call ConnectAsync first.");

            if (timeoutMs == 0) timeoutMs = _RequestTimeoutMs;

            for (int attempt = 0; ; attempt++)
            {
                JsonRpcRequest request = new JsonRpcRequest
                {
                    Method = method,
                    Params = parameters,
                    Id = Guid.NewGuid().ToString()
                };

                DateTime sentUtc = DateTime.UtcNow;
                string requestJson = VoltaicJsonSerializer.Serialize(request);
                LogMessage($"Sending request: {requestJson}");
                RaiseRequestSent(new RequestSentEventArgs(request));
                bool hadSession = !String.IsNullOrEmpty(SessionId);
                string? sentSessionId = SessionId;

                using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    cts.CancelAfter(timeoutMs);
                    try
                    {
                        using HttpRequestMessage httpRequest = CreatePostRequest(requestJson);
                        HttpResponseMessage httpResponse = await _HttpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);

                        // 404 to a request that carried a session: the session is gone, so start a new one (MUST).
                        if ((int)httpResponse.StatusCode == 404 && hadSession && attempt == 0 && method != "initialize" && _Streamable)
                        {
                            httpResponse.Dispose();
                            LogMessage($"Retrying {method} on a new session");
                            if (await RecoverSessionAsync(sentSessionId, token).ConfigureAwait(false)) continue;
                            throw McpProtocolException.SessionNotFound();
                        }

                        httpResponse.EnsureSuccessStatusCode();
                        CaptureSessionId(httpResponse);

                        string responseJson = await ReadResponseBodyAsync(httpResponse, request.Id, cts.Token).ConfigureAwait(false);
                        LogMessage($"Received response: {responseJson}");

                        JsonRpcResponse? response = VoltaicJsonSerializer.Deserialize<JsonRpcResponse>(responseJson, JsonLimits.Serializer);
                        if (response == null)
                        {
                            throw new Exception("Invalid response from server");
                        }

                        RaiseResponseReceived(new ResponseReceivedEventArgs(request, response, sentUtc));
                        return response;
                    }
                    catch (McpProtocolException lost) when (lost.Code == -32001 && hadSession && attempt == 0 && method != "initialize" && _Streamable)
                    {
                        // A resumed response stream found the session gone: start a new session and send the request again.
                        LogMessage($"Retrying {method} on a new session after its response stream was lost");
                        if (!await RecoverSessionAsync(sentSessionId, token).ConfigureAwait(false)) throw;
                    }
                    catch (OperationCanceledException) when (method != "initialize" && method != "notifications/cancelled")
                    {
                        SendCancellation(request.Id, token.IsCancellationRequested);
                        throw;
                    }
                }
            }
        }

        // Tells the server to stop working on a request the client gave up on (handshake-era sessions; on 2026-07-28
        // closing the response stream is the cancellation signal).
        private void SendCancellation(object? requestId, bool cancelledByCaller)
        {
            if (_Stateless || requestId == null) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await NotifyAsync("notifications/cancelled", new McpCancelledNotification
                    {
                        RequestId = requestId,
                        Reason = cancelledByCaller ? "The request was cancelled by the client." : "The request timed out."
                    }).ConfigureAwait(false);
                }
                catch
                {
                    // The session may be gone.
                }
            });
        }

        /// <summary>
        /// Returns the JSON-RPC response body for a request. Streamable HTTP servers may answer a POST with either
        /// <c>application/json</c> or an SSE stream (<c>text/event-stream</c>) that carries notifications, server
        /// requests, and then the response; the specification requires clients to support both. For a stream, events
        /// are read as they arrive: notifications are raised through <see cref="NotificationReceived"/>, server
        /// requests are answered, and reading stops at the response whose id matches <paramref name="requestId"/>.
        /// When the stream ends early after an event ID, it is resumed with GET and <c>Last-Event-ID</c> (handshake
        /// era only). Returns an empty string when no response arrives.
        /// </summary>
        private async Task<string> ReadResponseBodyAsync(HttpResponseMessage httpResponse, object? requestId, CancellationToken token)
        {
            string? mediaType = httpResponse.Content.Headers.ContentType?.MediaType;
            if (!StringComparer.OrdinalIgnoreCase.Equals(mediaType, "text/event-stream"))
            {
                return await ReadBoundedStringAsync(httpResponse.Content, token).ConfigureAwait(false);
            }

            string requestIdJson = VoltaicJsonSerializer.Serialize(requestId);
            string? lastEventId;
            int? retryMs;
            using (Stream stream = await httpResponse.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
            {
                SseEventReader events = new SseEventReader(reader, null, () => _MaxMessageSize);
                try
                {
                    SseEvent? sseEvent;
                    while ((sseEvent = await events.ReadEventAsync(token).ConfigureAwait(false)) != null)
                    {
                        string? response = HandleStreamedMessage(sseEvent.Data, requestIdJson);
                        if (response != null) return response;
                    }
                }
                catch (IOException ex)
                {
                    LogMessage($"Response stream interrupted: {ex.Message}");
                }
                catch (HttpRequestException ex)
                {
                    LogMessage($"Response stream interrupted: {ex.Message}");
                }

                lastEventId = events.LastEventId;
                retryMs = events.RetryMs;
            }

            // Resumption exists only in the handshake era (2025-03-26 to 2025-11-25); 2026-07-28 has none. The Streamable
            // HTTP endpoint resumes with or without a session (sessions are optional); the legacy /events endpoint
            // needs one.
            if (!_Stateless && AutoReconnectSse && !String.IsNullOrEmpty(lastEventId) && !String.IsNullOrEmpty(_EventsUrl)
                && (_Streamable || !String.IsNullOrEmpty(SessionId)))
            {
                return await ResumeResponseStreamAsync(lastEventId!, retryMs, requestIdJson, token).ConfigureAwait(false);
            }

            return String.Empty;
        }

        // A 404 to a request that carried a session means the server ended the session; Streamable HTTP clients must
        // start a new one. Concurrent callers that saw the same lost session share one new session. Returns true when
        // a session is available afterwards.
        private async Task<bool> RecoverSessionAsync(string? lostSessionId, CancellationToken token)
        {
            if (!_Streamable || String.IsNullOrEmpty(lostSessionId)) return false;
            await _RecoverLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!StringComparer.Ordinal.Equals(SessionId, lostSessionId)) return !String.IsNullOrEmpty(SessionId);

                LogMessage($"Session {lostSessionId} was not found; starting a new session");
                using (System.Diagnostics.Activity? recover = VoltaicOperation.StartSpan(VoltaicTelemetryNames.SpanMcpSessionRecover))
                {
                    try
                    {
                        SessionId = null;
                        _HandshakeComplete = false;
                        _SseLastEventId = null;
                        await PerformHandshakeAsync(token).ConfigureAwait(false);
                        if (_SseWanted) await StartSseAsync(token).ConfigureAwait(false);
                        bool recovered = !String.IsNullOrEmpty(SessionId) || _HandshakeComplete;
                        VoltaicInstruments.SessionRecovery(recovered);
                        if (!recovered) recover?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, "not_recovered");
                        return recovered;
                    }
                    catch (Exception ex)
                    {
                        VoltaicInstruments.SessionRecovery(false);
                        recover?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, ex.GetType().Name);
                        VoltaicOperation.RecordException(recover, ex);
                        throw;
                    }
                }
            }
            finally
            {
                _RecoverLock.Release();
            }
        }

        // Reads a response body up to MaxMessageSize bytes; a larger body (declared or actual) throws.
        private async Task<string> ReadBoundedStringAsync(HttpContent content, CancellationToken token)
        {
            int limit = _MaxMessageSize;
            if (content.Headers.ContentLength > limit) throw new MessageTooLargeException(limit);
            using (Stream stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false))
            using (MemoryStream body = new MemoryStream())
            {
                byte[] chunk = new byte[16384];
                while (true)
                {
                    int read = await stream.ReadAsync(chunk, 0, chunk.Length, token).ConfigureAwait(false);
                    if (read == 0) break;
                    if (body.Length + read > limit) throw new MessageTooLargeException(limit);
                    body.Write(chunk, 0, read);
                }

                return Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length);
            }
        }

        // Records a JSON-RPC error response on a client call operation.
        private static void RecordResponse(VoltaicOperation? operation, JsonRpcResponse response)
        {
            if (operation == null || response.Error == null) return;
            operation.SetSpanTag(VoltaicTelemetryNames.AttrJsonRpcErrorCode, response.Error.Code);
            operation.SetError(VoltaicInstruments.CodeLabel(response.Error.Code));
        }

        private HttpRequestMessage CreatePostRequest(string requestJson)
        {
            HttpRequestMessage httpRequest = new HttpRequestMessage(HttpMethod.Post, _RpcUrl);
            VoltaicTraceContext.Inject(httpRequest);
            httpRequest.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");
            httpRequest.Headers.Accept.ParseAdd("application/json");
            httpRequest.Headers.Accept.ParseAdd("text/event-stream");

            if (!String.IsNullOrEmpty(SessionId))
            {
                httpRequest.Headers.Add(McpProtocol.SessionIdHeader, SessionId);
            }

            // After initialize, every request carries the negotiated version, with or without a session; in stateless
            // mode every POST carries the version in use.
            if (!String.IsNullOrEmpty(SessionId) || _HandshakeComplete || _Stateless)
            {
                httpRequest.Headers.Add(McpProtocol.ProtocolVersionHeader, _ProtocolVersion);
            }

            return httpRequest;
        }

        private void CaptureSessionId(HttpResponseMessage httpResponse)
        {
            if (httpResponse.Headers.TryGetValues(McpProtocol.SessionIdHeader, out System.Collections.Generic.IEnumerable<string>? sessionHeaders) ||
                httpResponse.Headers.TryGetValues(McpProtocol.LegacySessionIdHeader, out sessionHeaders))
            {
                foreach (string sessionHeader in sessionHeaders)
                {
                    SessionId = sessionHeader;
                    break;
                }
            }
        }
    }
}
