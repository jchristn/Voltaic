namespace Voltaic.Mcp
{
    using Voltaic.Core;
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    public partial class McpHttpServer
    {
        // Dispatches one JSON-RPC message (not a batch) through the shared MCP processor and writes the response:
        // JSON, or an SSE stream when the handler sends related notifications or a keep-alive is needed.
        private async Task DispatchSingleAsync(
            HttpListenerContext context,
            string requestBody,
            ClientConnection connection,
            bool hasSession,
            bool mayIssueSession,
            string? statelessVersion,
            CancellationToken token)
        {
            JsonElement root;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(requestBody, JsonLimits.Document))
                {
                    root = document.RootElement.Clone();
                }
            }
            catch (JsonException)
            {
                if (mayIssueSession) connection.Dispose();
                await WriteJsonRpcErrorAsync(context, 400, null, new McpProtocolException(-32700, "Parse error"), token).ConfigureAwait(false);
                return;
            }

            McpEnvelope envelope = McpEnvelope.Parse(root);
            if (IsRejectedNotification(envelope))
            {
                if (mayIssueSession) connection.Dispose();
                McpProtocolException rejection = envelope.Error != null
                    ? new McpProtocolException(envelope.Error.Code, envelope.Error.Message ?? "Invalid notification.")
                    : new McpProtocolException(-32600, $"Invalid Request: '{envelope.Method}' is a request and must include a string or integer id.");
                await WriteJsonRpcErrorAsync(context, 400, null, rejection, token).ConfigureAwait(false);
                return;
            }

            if (envelope.Kind == McpEnvelopeKind.Response)
            {
                AcceptClientResponse(context, connection, mayIssueSession, hasSession);
                return;
            }

            McpSessionState state = StateOf(connection);
            bool sessionHeader = hasSession;

            // A session's POST response stream is resumable (MCP 2025-03-26 and later): its events carry IDs and are
            // logged, and from 2025-11-25 it starts with a priming event. Stateless requests have no session to
            // resume on. A replay buffer of 0 keeps the IDs and priming event but retains nothing to replay.
            Func<SseStreamLog>? openLog = null;
            bool prime = false;
            if (hasSession && statelessVersion == null)
            {
                string streamSessionId = connection.SessionId;
                // A session removed while its request ran gets a stream that is not retained, so nothing is kept for it.
                openLog = () => _Sessions.ContainsKey(streamSessionId)
                    ? _SseStreams.GetOrAdd(streamSessionId, _ => new SseSessionStreams(_MaxResumableStreamsPerSession)).OpenRequestStream(_SseReplayBufferSize)
                    : new SseSessionStreams(1).OpenRequestStream(_SseReplayBufferSize);
                string? negotiated = state.NegotiatedVersion;
                prime = negotiated != null && String.CompareOrdinal(negotiated, McpProtocol.ProtocolVersion20251125) >= 0;
            }

            using CancellationTokenSource requestTokenSource = CancellationTokenSource.CreateLinkedTokenSource(token);

            // On 2026-07-28 a client that closes the response stream cancels the request (found by any failed write).
            Action? onDisconnect = statelessVersion != null ? () => requestTokenSource.Cancel() : null;
            McpHttpResponseWriter writer = new McpHttpResponseWriter(context, response =>
            {
                HttpAccessGuard.ApplyCorsHeaders(context, _EnableCors, _CorsHeaders);
                if (sessionHeader) SetSessionIdHeaders(response, connection.SessionId);
            }, openLog, prime, _SseRetryIntervalMs, onDisconnect);
            using CancellationTokenSource keepAliveStop = new CancellationTokenSource();
            Task keepAlive = statelessVersion != null && envelope.Kind == McpEnvelopeKind.Request && _ResponseKeepAliveMs > 0
                ? RunKeepAliveAsync(writer, requestTokenSource, keepAliveStop.Token)
                : Task.CompletedTask;

            McpHandledResponse? handled;
            try
            {
                handled = await _Processor.HandleAsync(
                    envelope,
                    state,
                    statelessVersion,
                    true,
                    (notification, ct) => writer.NotifyAsync(McpMessageProcessor.SerializeNotification(notification, state), ct),
                    requestTokenSource.Token).ConfigureAwait(false);
            }
            finally
            {
                keepAliveStop.Cancel();
                await keepAlive.ConfigureAwait(false);
            }

            // A request counts as activity when it ends too, so a session is idle only after its last request finished.
            connection.MarkActivity();

            if (mayIssueSession)
            {
                if (envelope.Method == "initialize" && handled != null && handled.Response.Error == null)
                {
                    RegisterSession(connection);
                    sessionHeader = true;
                }
                else
                {
                    connection.Dispose();
                }
            }

            if (sessionHeader && state.NegotiatedVersion != null) _SessionVersions[connection.SessionId] = state.NegotiatedVersion;

            if (handled == null)
            {
                if (envelope.Kind == McpEnvelopeKind.Request)
                {
                    // The client cancelled the request: no response is sent, and the stream simply ends.
                    await writer.EndWithoutResponseAsync(token).ConfigureAwait(false);
                }
                else
                {
                    await writer.CompleteAsync(null, 202, token).ConfigureAwait(false);
                    LogMessage($"MCP notification accepted: {envelope.Method}");
                }

                return;
            }

            if (handled.InsufficientScope != null && !writer.IsStreaming)
            {
                await WriteInsufficientScopeAsync(context, envelope.ResponseId, handled.InsufficientScope, handled.Response.Error?.Message, sessionHeader ? connection.SessionId : null, token).ConfigureAwait(false);
                return;
            }

            string responseJson = _Processor.SerializeResponse(handled.Response, handled.StatelessVersion, envelope.Method, state);
            await writer.CompleteAsync(responseJson, StatusFor(handled.Response.Error, handled.StatelessVersion != null), token).ConfigureAwait(false);
            LogMessage($"MCP response{(sessionHeader ? " to session " + connection.SessionId : "")}: {responseJson}");
        }

        // Keeps a stateless response alive while the handler runs. A keep-alive that cannot be written means the client
        // closed the stream, which 2026-07-28 defines as cancellation of the request.
        private async Task RunKeepAliveAsync(McpHttpResponseWriter writer, CancellationTokenSource request, CancellationToken stop)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await Task.Delay(_ResponseKeepAliveMs, stop).ConfigureAwait(false);
                    if (!await writer.KeepAliveAsync(stop).ConfigureAwait(false))
                    {
                        LogMessage("The client closed the response stream; cancelling the request.");
                        request.Cancel();
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        // HTTP status for a JSON-RPC response. Stateless-era requests: an unknown method is 404, and a header mismatch,
        // missing client capability, or unsupported version is 400. Everything else travels with 200.
        private static int StatusFor(JsonRpcError? error, bool stateless)
        {
            if (error == null || !stateless) return 200;
            if (error.Code == -32601) return 404;
            if (error.Code == -32020 || error.Code == -32021 || error.Code == -32022) return 400;
            return 200;
        }

        // The id to echo in an error: only a request's (a message with a method and an id).
        private static object? RequestIdOf(JsonRpcRequest? request)
        {
            if (request == null || String.IsNullOrEmpty(request.Method)) return null;
            return IsValidRequestId(request.Id) ? request.Id : null;
        }

        // The revision that governs an HTTP request: its MCP-Protocol-Version header, else its session's negotiated
        // version, else the header-less default (2025-03-26).
        private string RevisionOfRequest(HttpListenerContext context)
        {
            string? header = context.Request.Headers[McpProtocol.ProtocolVersionHeader];
            if (!String.IsNullOrWhiteSpace(header)) return header.Trim();
            string? sessionId = context.Request.Headers[McpProtocol.SessionIdHeader];
            if (!String.IsNullOrEmpty(sessionId) && _Sessions.TryGetValue(sessionId, out ClientConnection? connection))
            {
                string? negotiated = (connection.ProtocolState as McpSessionState)?.NegotiatedVersion;
                if (negotiated != null) return negotiated;
            }

            return McpProtocol.HeaderlessProtocolVersion;
        }

        // An MCP request ID is a string or an integer; any other value is answered as unreadable.
        private static bool IsValidRequestId(object? id)
        {
            if (id is JsonElement element)
            {
                return element.ValueKind == JsonValueKind.String
                    || (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out long _));
            }

            return id is string || id is int || id is long;
        }

        // An error that answers no identifiable request (a notification, a client response, a body that could not be
        // read, a batch, or a GET or DELETE) has no id: pass the id only when the body was a request. Without one, the id
        // is omitted under 2025-11-25 and later, whose schemas make it optional, and is null under earlier revisions, as
        // JSON-RPC 2.0 requires; an id that is not a string or an integer is never echoed.
        private async Task WriteJsonRpcErrorAsync(HttpListenerContext context, int statusCode, object? id, McpProtocolException error, CancellationToken token)
        {
            if (statusCode == 404 && error.Code == -32001) VoltaicInstruments.SessionRejected(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, "not_found");
            else if (statusCode == 400 && error.Code == -32600 && error.Message.StartsWith("Missing MCP-Session-Id", StringComparison.Ordinal)) VoltaicInstruments.SessionRejected(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, "session_required");
            else if (statusCode == 503) VoltaicInstruments.SessionRejected(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, "max_sessions");
            HttpAccessGuard.ApplyCorsHeaders(context, _EnableCors, _CorsHeaders);

            JsonRpcResponse response = new JsonRpcResponse
            {
                Error = error.ToJsonRpcError(),
                Id = IsValidRequestId(id) ? id : null
            };

            string json = McpMessageProcessor.SerializeError(response, RevisionOfRequest(context));

            context.Response.StatusCode = statusCode;
            context.Response.ContentType = "application/json";
            byte[] buffer = Encoding.UTF8.GetBytes(json);
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            context.Response.Close();
        }

        private void AcceptClientResponse(HttpListenerContext context, ClientConnection connection, bool isProvisional, bool hasSession)
        {
            if (isProvisional) connection.Dispose();

            HttpAccessGuard.ApplyCorsHeaders(context, _EnableCors, _CorsHeaders);
            if (hasSession) SetSessionIdHeaders(context.Response, connection.SessionId);
            context.Response.StatusCode = 202;
            context.Response.Close();
            LogMessage($"Accepted a JSON-RPC response from the client{(hasSession ? " on session " + connection.SessionId : "")}; no server request was pending");
        }

        /// <summary>
        /// Returns true when the body is a single JSON-RPC response or error object (it has an id and a
        /// result or error, and no method).
        /// </summary>
        private static bool IsJsonRpcResponseMessage(string body)
        {
            if (String.IsNullOrWhiteSpace(body)) return false;

            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, JsonLimits.Document))
                {
                    return IsJsonRpcResponseElement(document.RootElement);
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool IsJsonRpcResponseElement(JsonElement element)
        {
            return element.ValueKind == JsonValueKind.Object
                && !element.TryGetProperty("method", out JsonElement _)
                && element.TryGetProperty("id", out JsonElement _)
                && (element.TryGetProperty("result", out JsonElement _) || element.TryGetProperty("error", out JsonElement _));
        }

        private static bool IsBatchBody(string body)
        {
            if (String.IsNullOrEmpty(body))
            {
                return false;
            }

            foreach (char character in body)
            {
                if (Char.IsWhiteSpace(character))
                {
                    continue;
                }

                return character == '[';
            }

            return false;
        }

        private string ResolveHandshakeVersion(string sessionId, HttpListenerContext context)
        {
            if (_SessionVersions.TryGetValue(sessionId, out string? stored) && !String.IsNullOrEmpty(stored))
            {
                return stored;
            }

            string? header = context.Request.Headers[McpProtocol.ProtocolVersionHeader];
            if (!String.IsNullOrWhiteSpace(header) && McpProtocol.IsSupportedVersion(header))
            {
                return header!;
            }

            // No negotiated version and no header: the Streamable HTTP specification says to assume 2025-03-26.
            return McpProtocol.HeaderlessProtocolVersion;
        }

        // Processes a JSON-RPC batch (2025-03-26 sessions only) through the shared processor.
        private async Task DispatchBatchAsync(HttpListenerContext context, string body, ClientConnection connection, CancellationToken token)
        {
            List<JsonElement> elements;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, JsonLimits.Document))
                {
                    elements = document.RootElement.EnumerateArray().Select(element => element.Clone()).ToList();
                }
            }
            catch (JsonException)
            {
                await WriteJsonRpcErrorAsync(context, 400, null, new McpProtocolException(-32700, "Parse error"), token).ConfigureAwait(false);
                return;
            }

            if (elements.Count == 0)
            {
                await WriteJsonRpcErrorAsync(context, 400, null, new McpProtocolException(-32600, "Invalid Request: an empty JSON-RPC batch is not allowed."), token).ConfigureAwait(false);
                return;
            }

            McpSessionState state = StateOf(connection);
            List<Task<string?>> pending = new List<Task<string?>>();
            string? requiredScope = null;
            bool rejectedNotification = false;
            foreach (JsonElement element in elements)
            {
                McpEnvelope envelope = McpEnvelope.Parse(element);
                if (envelope.Method == "initialize")
                {
                    if (envelope.IdKey != null) state.RecordFinished(envelope.IdKey);
                    pending.Add(Task.FromResult<string?>(VoltaicJsonSerializer.Serialize(new JsonRpcResponse
                    {
                        Id = envelope.ResponseId,
                        Error = new JsonRpcError { Code = -32600, Message = "Invalid Request: initialize must not be part of a JSON-RPC batch." }
                    })));
                    continue;
                }

                if (IsRejectedNotification(envelope))
                {
                    // Nothing to answer: the batch fails with an HTTP error unless it also carries requests.
                    rejectedNotification = true;
                    continue;
                }

                // A request that names the stateless revision follows its rules, which allow no batches.
                if (envelope.Kind != McpEnvelopeKind.Invalid && envelope.Method != null && McpMessageProcessor.NamesStatelessVersion(envelope))
                {
                    // A notification naming the stateless revision cannot be accepted in a batch either.
                    if (envelope.Kind == McpEnvelopeKind.Notification) rejectedNotification = true;
                    if (envelope.Kind == McpEnvelopeKind.Request)
                    {
                        if (envelope.IdKey != null) state.RecordFinished(envelope.IdKey);
                        pending.Add(Task.FromResult<string?>(VoltaicJsonSerializer.Serialize(new JsonRpcResponse
                        {
                            Id = envelope.ResponseId,
                            Error = new JsonRpcError { Code = -32600, Message = $"Invalid Request: protocol version {McpProtocol.ProtocolVersion20260728} does not allow JSON-RPC batches; send the request on its own." }
                        })));
                    }

                    continue;
                }

                pending.Add(HandleBatchElementAsync(envelope, state, scope => requiredScope ??= scope, token));
            }

            List<string> responses = (await Task.WhenAll(pending).ConfigureAwait(false)).Where(json => json != null).Select(json => json!).ToList();
            connection.MarkActivity();

            // A request that failed for a missing scope makes the whole response a 403 with the challenge, as
            // authorization errors require an HTTP status; the body still carries every response.
            if (requiredScope != null && responses.Count > 0)
            {
                await WriteInsufficientScopeBodyAsync(context, requiredScope, "[" + String.Join(",", responses) + "]", connection.SessionId, token).ConfigureAwait(false);
                return;
            }

            HttpAccessGuard.ApplyCorsHeaders(context, _EnableCors, _CorsHeaders);
            SetSessionIdHeaders(context.Response, connection.SessionId);

            if (responses.Count == 0)
            {
                // A batch of only notifications and responses has nothing to answer: 202 with no body, unless the
                // server could not accept one of its notifications.
                context.Response.StatusCode = rejectedNotification ? 400 : 202;
                context.Response.Close();
                return;
            }

            byte[] buffer = Encoding.UTF8.GetBytes("[" + String.Join(",", responses) + "]");
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            context.Response.Close();
        }

        private static bool IsRejectedNotification(McpEnvelope envelope)
        {
            // A request method without an id is a request missing its ID: it has nothing to answer and must not run.
            if (McpMessageProcessor.IsRequestWithoutId(envelope)) return true;
            if (envelope.Kind != McpEnvelopeKind.Invalid) return false;
            JsonElement message = envelope.Message;
            if (message.ValueKind != JsonValueKind.Object) return false;
            bool hasId = message.TryGetProperty("id", out JsonElement _);
            bool hasMethod = message.TryGetProperty("method", out JsonElement _);
            return !hasId || !hasMethod;
        }

        private async Task<string?> HandleBatchElementAsync(McpEnvelope envelope, McpSessionState state, Action<string> onInsufficientScope, CancellationToken token)
        {
            McpHandledResponse? handled = await _Processor.HandleAsync(envelope, state, null, true, null, token).ConfigureAwait(false);
            if (handled == null) return null;
            if (handled.InsufficientScope != null) onInsufficientScope(handled.InsufficientScope);
            return _Processor.SerializeResponse(handled.Response, handled.StatelessVersion, envelope.Method, state);
        }
    }
}
