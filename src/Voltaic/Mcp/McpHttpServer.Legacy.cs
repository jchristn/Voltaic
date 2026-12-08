namespace Voltaic.Mcp
{
    using Voltaic.Core;
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    public partial class McpHttpServer
    {
        private async Task HandleRpcRequestAsync(HttpListenerContext context, string? preReadBody, CancellationToken token)
        {
            if (context.Request.HttpMethod != "POST")
            {
                context.Response.StatusCode = 405;
                context.Response.Headers["Allow"] = "POST, OPTIONS";
                context.Response.Close();
                return;
            }

            // Read request body, unless the authentication step already read it
            string requestBody = preReadBody ?? await ReadRequestBodyAsync(context).ConfigureAwait(false);

            // A client that chose the stateless revision from server/discover gets stateless results here
            // too, without a session. Requests without stateless signals keep the JSON-RPC behavior below.
            JsonRpcRequest? incomingRequest = null;
            try
            {
                incomingRequest = VoltaicJsonSerializer.Deserialize<JsonRpcRequest>(requestBody, JsonLimits.Serializer);
            }
            catch (JsonException)
            {
            }

            if (await TryHandleStatelessPostAsync(context, incomingRequest, requestBody, token).ConfigureAwait(false))
            {
                return;
            }

            // Resolve the session. A request with a session ID must name a live session the server issued.
            // A request without one is served on a temporary connection; it becomes a session only when
            // it is a successful initialize, so plain request/response callers never leave sessions behind.
            string? requestedSessionId = GetSessionId(context);
            ClientConnection? connection;
            bool isProvisional = false;

            if (!String.IsNullOrEmpty(requestedSessionId))
            {
                if (!TryGetActiveSession(requestedSessionId!, out connection) || connection == null)
                {
                    await WriteJsonRpcErrorAsync(context, 404, RequestIdOf(incomingRequest), McpProtocolException.SessionNotFound(), token).ConfigureAwait(false);
                    return;
                }
            }
            else
            {
                connection = CreateProvisionalConnection(requireInitialize: true);
                StateOf(connection).RateLimitKey = RateLimitClientFor(context);
                isProvisional = true;
            }

            string sessionId = connection.SessionId;
            bool hasSession = !isProvisional;

            LogMessage(isProvisional
                ? $"RPC request without a session: {requestBody}"
                : $"RPC request from session {sessionId}: {requestBody}");

            // /rpc follows the MCP lifecycle like every transport: without a session only initialize and ping are
            // served (other requests get -32600), and a successful initialize creates the session.
            await DispatchSingleAsync(context, requestBody, connection, hasSession, isProvisional, null, token).ConfigureAwait(false);
        }

        private async Task HandleSseRequestAsync(HttpListenerContext context, CancellationToken token)
        {
            if (context.Request.HttpMethod != "GET")
            {
                context.Response.StatusCode = 405;
                context.Response.Headers["Allow"] = "GET, OPTIONS";
                context.Response.Close();
                return;
            }

            string sessionId = GetStreamSessionId(context) ?? "";
            if (String.IsNullOrEmpty(sessionId))
            {
                await SendTextResponseAsync(context, 400, "Missing session ID. Send initialize to the JSON-RPC endpoint first.", token).ConfigureAwait(false);
                return;
            }

            if (!TryGetActiveSession(sessionId, out ClientConnection? connection) || connection == null)
            {
                await SendTextResponseAsync(context, 404, "Invalid or terminated session ID.", token).ConfigureAwait(false);
                return;
            }

            // Set up SSE headers
            HttpAccessGuard.ApplyCorsHeaders(context, _EnableCors, _CorsHeaders);

            context.Response.ContentType = "text/event-stream";
            context.Response.AddHeader("Cache-Control", "no-cache");
            context.Response.AddHeader("Connection", "keep-alive");
            context.Response.SendChunked = true;

            LogMessage($"SSE connection established for session {sessionId}");
            VoltaicInstruments.SseStream("events", 1);

            // The stream ends when the server stops or the session ends (terminated or expired).
            using CancellationTokenSource streamSource = CancellationTokenSource.CreateLinkedTokenSource(token, StateOf(connection).Closed);
            CancellationToken streamToken = streamSource.Token;

            try
            {
                await SendSsePreludeAsync(context.Response, token).ConfigureAwait(false);

                // Keep connection alive and send notifications
                while (!streamToken.IsCancellationRequested && _Sessions.ContainsKey(sessionId))
                {
                    using (CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(streamToken))
                    {
                        timeoutCts.CancelAfter(_SseHeartbeatInterval);

                        try
                        {
                            JsonRpcRequest? notification = await connection.DequeueAsync(timeoutCts.Token).ConfigureAwait(false);

                            if (notification != null)
                            {
                                await SendSseNotificationAsync(context.Response, notification, token).ConfigureAwait(false);
                            }
                        }
                        catch (OperationCanceledException) when (!streamToken.IsCancellationRequested)
                        {
                            // An open stream is activity: keep the session from idle expiry.
                            connection.MarkActivity();
                            await SendSseKeepAliveAsync(context.Response, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (streamToken.IsCancellationRequested)
                        {
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"SSE error for session {sessionId}: {ex.Message}");
            }
            finally
            {
                VoltaicInstruments.SseStream("events", -1);
                context.Response.Close();
                LogMessage($"SSE connection closed for session {sessionId}");
            }
        }

        private static async Task WriteSseAsync(HttpListenerResponse response, string text, CancellationToken token)
        {
            byte[] buffer = Encoding.UTF8.GetBytes(text);
            await response.OutputStream.WriteAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            await response.OutputStream.FlushAsync(token).ConfigureAwait(false);
        }

        private async Task SendSsePreludeAsync(HttpListenerResponse response, CancellationToken token)
        {
            await response.OutputStream.WriteAsync(_SseConnectedPrelude, 0, _SseConnectedPrelude.Length, token).ConfigureAwait(false);
            await response.OutputStream.FlushAsync(token).ConfigureAwait(false);
        }

        private async Task SendSseNotificationAsync(HttpListenerResponse response, JsonRpcRequest notification, CancellationToken token)
        {
            string json = VoltaicJsonSerializer.Serialize(notification);
            string sseMessage = $"data: {json}\n\n";
            byte[] buffer = Encoding.UTF8.GetBytes(sseMessage);

            await response.OutputStream.WriteAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            await response.OutputStream.FlushAsync(token).ConfigureAwait(false);
        }

        private async Task SendSseKeepAliveAsync(HttpListenerResponse response, CancellationToken token)
        {
            await response.OutputStream.WriteAsync(_SseKeepAliveComment, 0, _SseKeepAliveComment.Length, token).ConfigureAwait(false);
            await response.OutputStream.FlushAsync(token).ConfigureAwait(false);
        }
    }
}
