namespace Voltaic.Mcp
{
    using Voltaic.Core;
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.WebSockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    public partial class McpWebsocketsServer
    {
        /// <summary>
        /// Asynchronously broadcasts a notification to connected clients that completed <c>initialize</c> (MCP sends
        /// nothing but pings before it). A client whose negotiated revision does not define <paramref name="method"/>
        /// is skipped, and the notification is reduced to what each client's revision defines.
        /// </summary>
        /// <param name="method">The name of the notification method.</param>
        /// <param name="parameters">The parameters to pass with the notification. Can be null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        public Task BroadcastNotificationAsync(string method, object? parameters = null, CancellationToken token = default)
        {
            return McpServerNotifications.BroadcastAsync(Sessions(), method, parameters, token);
        }

        /// <summary>
        /// Notifies connected clients that completed <c>initialize</c> that the tool list changed.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        public Task NotifyToolsChangedAsync(CancellationToken token = default)
        {
            return McpServerNotifications.ListChangedAsync(_Endpoint.Subscriptions, Sessions(), "notifications/tools/list_changed", token);
        }

        /// <summary>
        /// Notifies connected clients that completed <c>initialize</c> that the resource list changed.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        public Task NotifyResourcesChangedAsync(CancellationToken token = default)
        {
            return McpServerNotifications.ListChangedAsync(_Endpoint.Subscriptions, Sessions(), "notifications/resources/list_changed", token);
        }

        /// <summary>
        /// Sends <c>notifications/resources/updated</c> to the clients subscribed to <paramref name="uri"/> with
        /// <c>resources/subscribe</c>.
        /// </summary>
        /// <param name="uri">Updated resource URI. Must not be null or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="uri"/> is null or empty.</exception>
        public Task NotifyResourceUpdatedAsync(string uri, CancellationToken token = default)
        {
            return McpServerNotifications.ResourceUpdatedAsync(_Endpoint.Subscriptions, Sessions(), uri, token);
        }

        /// <summary>
        /// Notifies connected clients that completed <c>initialize</c> that the prompt list changed.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        public Task NotifyPromptsChangedAsync(CancellationToken token = default)
        {
            return McpServerNotifications.ListChangedAsync(_Endpoint.Subscriptions, Sessions(), "notifications/prompts/list_changed", token);
        }

        /// <summary>
        /// Sends <c>notifications/progress</c> for the in-flight request that carries <paramref name="progressToken"/>.
        /// Called from a tool handler, the handler's own request is used; otherwise the notification is sent only when
        /// exactly one active request on any connection carries the token (tokens are unique only per client), and
        /// nothing is sent for a cancelled or finished request. Prefer <see cref="McpToolCallContext.ReportProgressAsync"/>,
        /// which is always scoped to the calling request.
        /// </summary>
        /// <param name="progressToken">Progress token from the request's <c>_meta</c>. Must not be null.</param>
        /// <param name="progress">Current progress value. Must increase with every notification.</param>
        /// <param name="total">Optional total progress value.</param>
        /// <param name="message">Optional human-readable progress text.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="progressToken"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="progress"/> does not increase.</exception>
        public async Task NotifyProgressAsync(object progressToken, double progress, double? total = null, string? message = null, CancellationToken token = default)
        {
            await McpServerNotifications.ProgressAsync(Sessions(), progressToken, progress, total, message, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Obsolete and does nothing. <c>notifications/cancelled</c> may only reference a request the sender issued, and
        /// the only requests an MCP server sends are its own pings, which it cancels itself when they time out.
        /// </summary>
        /// <param name="requestId">Ignored.</param>
        /// <param name="reason">Ignored.</param>
        /// <param name="token">Ignored.</param>
        /// <returns>A completed task.</returns>
        [Obsolete("A server may only cancel requests it sent; Voltaic servers send only pings and cancel those themselves. This method does nothing.")]
        public Task NotifyCancelledAsync(object requestId, string? reason = null, CancellationToken token = default)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Sends a <c>notifications/message</c> log entry to connected clients that completed <c>initialize</c>, when
        /// <paramref name="level"/> meets the level each set with <c>logging/setLevel</c> (everything when none was set).
        /// To log about a specific tool call, use <see cref="McpToolCallContext.LogAsync"/>.
        /// </summary>
        /// <param name="level">One of debug, info, notice, warning, error, critical, alert, emergency.</param>
        /// <param name="data">JSON-serializable log data.</param>
        /// <param name="logger">Optional logger name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="level"/> is not an MCP log level.</exception>
        public Task NotifyLogMessageAsync(string level, object? data, string? logger = null, CancellationToken token = default)
        {
            return McpServerNotifications.LogAsync(Sessions(), level, data, logger, token);
        }

        /// <summary>
        /// Kicks a client by disconnecting them from the server.
        /// </summary>
        /// <param name="clientId">The ID of the client to kick.</param>
        /// <returns>True if the client was found and kicked; otherwise, false.</returns>
        public bool KickClient(string clientId)
        {
            if (_Clients.TryRemove(clientId, out ClientConnection? client))
            {
                client.Dispose();
                LogMessage($"Kicked client: {clientId}");
                return true;
            }
            return false;
        }

        /// <summary>
        /// Gets a list of all currently connected client IDs.
        /// </summary>
        /// <returns>A list of client IDs.</returns>
        public List<string> GetConnectedClients()
        {
            return _Clients.Keys.ToList();
        }

        private async Task<HttpListenerContext?> AcceptContextAsync(CancellationToken token)
        {
            try
            {
                if (_IsStopping || _Listener == null || !_Listener.IsListening)
                {
                    return null;
                }

                return await _Listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
            catch (HttpListenerException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
            catch
            {
                return null;
            }
        }

        private async Task HandleClientAsync(HttpListenerContext context, CancellationToken token)
        {
            string clientId = $"client_{Interlocked.Increment(ref _ClientIdCounter)}";
            ClientConnection? client = null;
            long sessionStart = 0;
            string closeReason = "client_closed";

            // A connection's work never inherits the span that was current when the server started.
            System.Diagnostics.Activity.Current = null;

            try
            {
                if (!HttpAccessGuard.IsRemoteAllowed(context.Request, _RestrictToLoopbackClients))
                {
                    VoltaicInstruments.AccessDenied(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportWebSocket, "loopback_only");
                    LogMessage($"Rejected remote client {context.Request.RemoteEndPoint}: the server accepts loopback clients only");
                    await HttpAccessGuard.RejectAsync(context, 403, "Remote connections are not allowed.", token).ConfigureAwait(false);
                    return;
                }

                string? origin = HttpAccessGuard.GetOrigin(context.Request);
                if (!_OriginPolicy.IsAllowed(origin))
                {
                    VoltaicInstruments.AccessDenied(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportWebSocket, "origin");
                    LogMessage($"Rejected WebSocket upgrade from disallowed origin '{origin}'");
                    await HttpAccessGuard.RejectAsync(context, 403, "Origin not allowed.", token).ConfigureAwait(false);
                    return;
                }

                if (!context.Request.IsWebSocketRequest)
                {
                    context.Response.StatusCode = 400;
                    context.Response.Close();
                    LogMessage($"Rejected non-WebSocket request from {context.Request.RemoteEndPoint}");
                    return;
                }

                RpcCallContext? caller = null;
                Func<HttpListenerRequest, Task<AuthenticationResult>>? authenticationHandler = _AuthenticationHandler;
                if (authenticationHandler != null)
                {
                    AuthenticationResult authResult = await authenticationHandler(context.Request).ConfigureAwait(false);
                    if (!authResult.IsAuthenticated)
                    {
                        VoltaicInstruments.AccessDenied(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportWebSocket, authResult.StatusCode == 403 ? "insufficient_scope" : "authentication");
                        LogMessage($"Authentication failed for WebSocket upgrade from {context.Request.RemoteEndPoint}: {authResult.ErrorMessage ?? "no details"}");
                        await HttpAccessGuard.WriteAuthenticationFailureAsync(context, authResult, false, null, token).ConfigureAwait(false);
                        return;
                    }

                    caller = new RpcCallContext(authResult.Principal, authResult.Claims);
                }

                HttpListenerWebSocketContext webSocketContext = await context.AcceptWebSocketAsync(null).ConfigureAwait(false);
                WebSocket webSocket = webSocketContext.WebSocket;

                client = new ClientConnection(clientId, webSocket);
                client.MaxQueueSize = _MaxQueueSize;
                client.Caller = caller;
                ClientConnection connected = client;
                McpSessionState session = new McpSessionState { Owner = connected, CanPingClient = true };

                // Every connection of one principal from one address shares the rate limits.
                session.RateLimitKey = "ws|" + (caller?.Principal ?? String.Empty) + "|" + (context.Request.RemoteEndPoint?.Address.ToString() ?? clientId);
                session.Terminate = () => KickClient(connected.SessionId);
                session.Push = (json, ct) => SendToClientAsync(connected, json, ct);
                client.ProtocolState = session;
                _Clients.TryAdd(clientId, client);

                LogMessage($"Client connected: {clientId} from {context.Request.RemoteEndPoint}");
                sessionStart = VoltaicInstruments.SessionOpened(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportWebSocket);
                RaiseClientConnected(client);

                closeReason = await ReceiveLoopAsync(client, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                closeReason = "error";
                LogMessage($"Client {clientId} error: {ex.Message}");
            }
            finally
            {
                if (sessionStart != 0)
                {
                    if (closeReason == "client_closed" && token.IsCancellationRequested) closeReason = "server_stopped";
                    VoltaicInstruments.SessionClosed(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportWebSocket, closeReason, sessionStart);
                }

                if (client != null)
                {
                    (client.ProtocolState as McpSessionState)?.CancelAll();
                    _Clients.TryRemove(clientId, out ClientConnection? _);
                    RaiseClientDisconnected(client);
                    client.Dispose();
                    LogMessage($"Client disconnected: {clientId}");
                }
            }
        }
        
        // Returns the close reason for telemetry.
        private async Task<string> ReceiveLoopAsync(ClientConnection client, CancellationToken token)
        {
            string reason = "client_closed";
            byte[] buffer = new byte[Math.Min(_MaxMessageSize, 65536)];
            StringBuilder messageBuilder = new StringBuilder();
            long messageBytes = 0;
            // Decodes across frames, so a multi-byte UTF-8 character split between reads is preserved.
            Decoder decoder = new UTF8Encoding(false).GetDecoder();

            try
            {
                if (client.WebSocket != null)
                {
                    while (client.WebSocket.State == WebSocketState.Open && !token.IsCancellationRequested)
                    {
                        WebSocketReceiveResult result = await client.WebSocket.ReceiveAsync(
                            new ArraySegment<byte>(buffer), token).ConfigureAwait(false);

                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            await client.WebSocket.CloseAsync(
                                WebSocketCloseStatus.NormalClosure,
                                "Closing",
                                token).ConfigureAwait(false);
                            break;
                        }

                        if (result.MessageType == WebSocketMessageType.Binary)
                        {
                            // MCP messages are UTF-8 JSON text; a binary message is refused with 1003 (unsupported data)
                            // rather than dropped, so the peer does not wait for an answer.
                            LogMessage($"Closing {client.SessionId}: binary WebSocket messages are not supported");
                            VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportWebSocket, "binary_message");
                            reason = "protocol_error";
                            await client.WebSocket.CloseAsync(WebSocketCloseStatus.InvalidMessageType, "Binary messages are not supported", token).ConfigureAwait(false);
                            break;
                        }

                        if (result.MessageType == WebSocketMessageType.Text)
                        {
                            // A message larger than MaxMessageSize, however it is fragmented, closes the connection.
                            messageBytes += result.Count;
                            if (messageBytes > _MaxMessageSize)
                            {
                                LogMessage($"Closing {client.SessionId}: a message exceeded MaxMessageSize ({_MaxMessageSize} bytes)");
                                VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportWebSocket, "too_large");
                                reason = "protocol_error";
                                await client.WebSocket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "Message too big", token).ConfigureAwait(false);
                                break;
                            }

                            if (result.EndOfMessage) messageBytes = 0;
                            char[] chars = new char[decoder.GetCharCount(buffer, 0, result.Count, result.EndOfMessage)];
                            int decoded = decoder.GetChars(buffer, 0, result.Count, chars, 0, result.EndOfMessage);
                            messageBuilder.Append(chars, 0, decoded);

                            if (result.EndOfMessage)
                            {
                                string message = messageBuilder.ToString();
                                messageBuilder.Clear();

                                // The authenticated caller of the upgrade is ambient for every request on the socket.
                                using (RpcCallContext.Push(client.Caller))
                                {
                                    LogMessage($"Received from {client.SessionId}: {message}");
                                    McpSessionState session = client.ProtocolState as McpSessionState ?? new McpSessionState { Owner = client };
                                    await _Processor.ProcessAsync(message, session, (json, ct) => SendToClientAsync(client, json, ct), token).ConfigureAwait(false);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    reason = "error";
                    LogMessage($"Receive error for {client.SessionId}: {ex.Message}");
                }
            }

            return reason;
        }

        private async Task SendToClientAsync(ClientConnection client, string message, CancellationToken token = default)
        {
            try
            {
                if (client.WebSocket != null && client.WebSocket.State == WebSocketState.Open)
                {
                    byte[] buffer = Encoding.UTF8.GetBytes(message);

                    // A WebSocket allows one send at a time.
                    await client.WriteLock.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        await client.WebSocket.SendAsync(
                            new ArraySegment<byte>(buffer),
                            WebSocketMessageType.Text,
                            true,
                            token).ConfigureAwait(false);
                    }
                    finally
                    {
                        client.WriteLock.Release();
                    }

                    LogMessage($"Sent to {client.SessionId}: {message}");
                }
            }
            catch
            {
                // Client might be disconnected
            }
        }

        private IEnumerable<McpSessionState> Sessions()
        {
            return _Clients.Values.Select(client => client.ProtocolState).OfType<McpSessionState>().ToList();
        }
    }
}
