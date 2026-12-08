namespace Voltaic.Mcp
{
    using Voltaic.Core;
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;

    public partial class McpHttpServer
    {
        /// <summary>
        /// Broadcasts a notification to a specific session.
        /// The notification will be queued and delivered via the SSE connection if active.
        /// </summary>
        /// <param name="sessionId">The session ID to send the notification to.</param>
        /// <param name="method">The name of the notification method.</param>
        /// <param name="parameters">The parameters to pass with the notification. Can be null.</param>
        /// <returns>True if the notification was queued; false if the session does not exist.</returns>
        public bool SendNotificationToSession(string sessionId, string method, object? parameters = null)
        {
            if (_Sessions.TryGetValue(sessionId, out ClientConnection? connection))
            {
                JsonRpcRequest notification = new JsonRpcRequest
                {
                    Method = method,
                    Params = parameters
                };
                connection.Enqueue(notification);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Broadcasts a notification to all active sessions.
        /// Notifications are queued and delivered via SSE connections.
        /// </summary>
        /// <param name="method">The name of the notification method.</param>
        /// <param name="parameters">The parameters to pass with the notification. Can be null.</param>
        public void BroadcastNotification(string method, object? parameters = null)
        {
            JsonRpcRequest notification = new JsonRpcRequest
            {
                Method = method,
                Params = parameters
            };

            foreach (ClientConnection connection in _Sessions.Values)
            {
                connection.Enqueue(notification);
            }

            LogMessage($"Broadcast notification: {method}");
        }

        /// <summary>
        /// Notifies sessions that completed <c>initialize</c> that the tool list changed. Delivered on their GET stream.
        /// </summary>
        public void NotifyToolsChanged()
        {
            McpServerNotifications.ListChangedAsync(_Endpoint.Subscriptions, Sessions(), "notifications/tools/list_changed", CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Notifies sessions that completed <c>initialize</c> that the resource list changed.
        /// </summary>
        public void NotifyResourcesChanged()
        {
            McpServerNotifications.ListChangedAsync(_Endpoint.Subscriptions, Sessions(), "notifications/resources/list_changed", CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Sends <c>notifications/resources/updated</c> to the sessions subscribed to <paramref name="uri"/> with
        /// <c>resources/subscribe</c>.
        /// </summary>
        /// <param name="uri">Updated resource URI. Must not be null or empty.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="uri"/> is null or empty.</exception>
        public void NotifyResourceUpdated(string uri)
        {
            McpServerNotifications.ResourceUpdatedAsync(_Endpoint.Subscriptions, Sessions(), uri, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Notifies sessions that completed <c>initialize</c> that the prompt list changed.
        /// </summary>
        public void NotifyPromptsChanged()
        {
            McpServerNotifications.ListChangedAsync(_Endpoint.Subscriptions, Sessions(), "notifications/prompts/list_changed", CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Sends <c>notifications/progress</c> for the in-flight request of a session that carries
        /// <paramref name="progressToken"/>, on that request's response stream (the response becomes an SSE stream).
        /// Tool handlers can use <see cref="McpToolCallContext.ReportProgressAsync"/> instead.
        /// </summary>
        /// <param name="sessionId">Target session ID.</param>
        /// <param name="progressToken">Progress token from the request's <c>_meta</c>. Must not be null.</param>
        /// <param name="progress">Current progress value. Must increase with every notification.</param>
        /// <param name="total">Optional total progress value.</param>
        /// <param name="message">Optional human-readable progress text.</param>
        /// <returns>True when the session has an active request with that token and the notification was sent.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="progress"/> does not increase.</exception>
        public bool NotifyProgress(string sessionId, object progressToken, double progress, double? total = null, string? message = null)
        {
            if (!_Sessions.TryGetValue(sessionId, out ClientConnection? connection)) return false;
            return McpServerNotifications.ProgressAsync(new[] { StateOf(connection) }, progressToken, progress, total, message, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Obsolete and does nothing. <c>notifications/cancelled</c> may only reference a request the sender issued, and
        /// McpHttpServer sends no requests to clients, so it has nothing it may cancel.
        /// </summary>
        /// <param name="sessionId">Ignored.</param>
        /// <param name="requestId">Ignored.</param>
        /// <param name="reason">Ignored.</param>
        /// <returns>Always false.</returns>
        [Obsolete("A server may only cancel requests it sent, and McpHttpServer sends none. This method does nothing.")]
        public bool NotifyCancelled(string sessionId, object requestId, string? reason = null)
        {
            return false;
        }

        /// <summary>
        /// Queues a <c>notifications/message</c> log entry for a session when <paramref name="level"/> meets the level
        /// the session set with <c>logging/setLevel</c> (everything when none was set). To log about a specific tool
        /// call, use <see cref="McpToolCallContext.LogAsync"/>.
        /// </summary>
        /// <param name="sessionId">Target session ID.</param>
        /// <param name="level">One of debug, info, notice, warning, error, critical, alert, emergency.</param>
        /// <param name="data">JSON-serializable log data.</param>
        /// <param name="logger">Optional logger name.</param>
        /// <returns>True if the session was found.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="level"/> is not an MCP log level.</exception>
        public bool NotifyLogMessage(string sessionId, string level, object? data, string? logger = null)
        {
            if (!McpLogLevels.IsValid(level)) throw new ArgumentException($"'{level}' is not an MCP log level.", nameof(level));
            if (!_Sessions.TryGetValue(sessionId, out ClientConnection? connection)) return false;
            McpServerNotifications.LogAsync(new[] { StateOf(connection) }, level, data, logger, CancellationToken.None).GetAwaiter().GetResult();
            return true;
        }

        /// <summary>
        /// Gets a list of all active session IDs.
        /// </summary>
        /// <returns>A list of session IDs.</returns>
        public List<string> GetActiveSessions()
        {
            return _Sessions.Keys.ToList();
        }

        /// <summary>
        /// Gets a list of all currently connected client IDs.
        /// </summary>
        /// <returns>A list of client IDs.</returns>
        public List<string> GetConnectedClients()
        {
            return _Sessions.Keys.ToList();
        }

        /// <summary>
        /// Kicks a client by disconnecting them from the server.
        /// </summary>
        /// <param name="clientId">The ID of the client to kick.</param>
        /// <returns>True if the client was found and kicked; otherwise, false.</returns>
        public bool KickClient(string clientId)
        {
            if (RemoveSession(clientId, "kicked"))
            {
                LogMessage($"Kicked client: {clientId}");
                return true;
            }

            return false;
        }

        /// <summary>
        /// Removes a session and its notification queue.
        /// </summary>
        /// <param name="sessionId">The session ID to remove.</param>
        /// <returns>True if the session was found and removed; otherwise, false.</returns>
        public bool RemoveSession(string sessionId)
        {
            return RemoveSession(sessionId, "removed");
        }

        private bool RemoveSession(string sessionId, string reason)
        {
            if (_Sessions.TryRemove(sessionId, out ClientConnection? connection))
            {
                VoltaicInstruments.SessionClosed(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, reason, connection.TelemetryStart);
                _SessionVersions.TryRemove(sessionId, out string? _);
                (connection.ProtocolState as McpSessionState)?.CancelAll();
                _SseStreams.TryRemove(sessionId, out SseSessionStreams? _);
                RaiseClientDisconnected(connection);
                connection.Dispose();
                LogMessage($"Removed session: {sessionId}");
                return true;
            }
            return false;
        }

        /// <summary>
        /// Extracts the session ID from the Mcp-Session-Id header (or its legacy spelling).
        /// </summary>
        private string? GetSessionId(HttpListenerContext context)
        {
            return context.Request.Headers[McpProtocol.SessionIdHeader]
                ?? context.Request.Headers[McpProtocol.LegacySessionIdHeader];
        }

        /// <summary>
        /// Extracts the session ID for a GET (SSE) request. Besides the headers, the session query string
        /// parameter is accepted, because browser EventSource clients cannot set request headers. POST and
        /// DELETE never read the query string, so session IDs stay out of URLs and access logs there.
        /// </summary>
        private string? GetStreamSessionId(HttpListenerContext context)
        {
            return GetSessionId(context) ?? context.Request.QueryString["session"];
        }

        /// <summary>
        /// Returns the live session for an ID the server issued, marking it active. False when the ID was
        /// never issued, has expired, or was terminated, or when the session belongs to a different
        /// authenticated principal than the current request (a session is bound to the principal that
        /// created it, so another caller cannot adopt it).
        /// </summary>
        private bool TryGetActiveSession(string sessionId, out ClientConnection? connection)
        {
            connection = null;
            if (!_Sessions.TryGetValue(sessionId, out ClientConnection? found)) return false;

            string? owner = found.Caller?.Principal;
            string? caller = RpcCallContext.Current?.Principal;
            if (!StringComparer.Ordinal.Equals(owner, caller))
            {
                LogMessage($"Rejected session {sessionId}: it belongs to a different principal");
                return false;
            }

            found.MarkActivity();
            connection = found;
            return true;
        }

        /// <summary>
        /// Creates a connection that is not registered as a session. It becomes a session only if
        /// <see cref="RegisterSession"/> is called after the request succeeds.
        /// </summary>
        // The rate-limit client of a request without a session: the authenticated principal and the remote address.
        private string RateLimitClientFor(HttpListenerContext context)
        {
            // Behind a reverse proxy every request comes from the proxy's address; the application can name the client
            // (for example from a header the proxy sets).
            string? identified = null;
            Func<HttpListenerRequest, string?>? identify = ClientIdentifier;
            if (identify != null)
            {
                try
                {
                    identified = identify(context.Request);
                }
                catch (Exception ex)
                {
                    LogMessage($"ClientIdentifier failed: {ex.Message}");
                }
            }

            string address = !String.IsNullOrEmpty(identified) ? identified! : context.Request.RemoteEndPoint?.Address.ToString() ?? "unknown";
            string principal = RpcCallContext.Current?.Principal ?? String.Empty;
            return "http|" + principal + "|" + address;
        }

        private ClientConnection CreateProvisionalConnection(bool requireInitialize = true)
        {
            ClientConnection connection = new ClientConnection(Guid.NewGuid().ToString());
            connection.MaxQueueSize = _MaxQueueSize;
            McpSessionState state = new McpSessionState(requireInitialize) { Owner = connection };
            state.Push = (json, token) =>
            {
                JsonRpcRequest? notification = VoltaicJsonSerializer.Deserialize<JsonRpcRequest>(json, JsonLimits.Serializer);
                if (notification != null) connection.Enqueue(notification);
                return Task.CompletedTask;
            };
            connection.ProtocolState = state;
            return connection;
        }

        private static McpSessionState StateOf(ClientConnection connection)
        {
            return connection.ProtocolState as McpSessionState ?? new McpSessionState(false) { Owner = connection };
        }

        private IEnumerable<McpSessionState> Sessions()
        {
            return _Sessions.Values.Select(connection => connection.ProtocolState).OfType<McpSessionState>().ToList();
        }

        // A request served without a session earns one only when it is a successful initialize.
        private static bool ShouldIssueSession(JsonRpcRequest? request, JsonRpcResponse response)
        {
            if (request == null || request.Id == null || response.Error != null || response.Result == null) return false;
            return IsInitializeRequest(request);
        }

        private static bool IsInitializeRequest(JsonRpcRequest? request)
        {
            return request != null && StringComparer.Ordinal.Equals(request.Method, "initialize");
        }

        /// <summary>
        /// Registers a provisional connection as a session and raises <see cref="ClientConnected"/>.
        /// </summary>
        private void RegisterSession(ClientConnection connection)
        {
            connection.Caller = RpcCallContext.Current;

            // The session keeps the rate-limit client of its initialize (principal and remote address), so opening more
            // sessions never multiplies a client's limit. A client over MaxSessionsPerClient loses its least recently
            // active sessions.
            string? client = StateOf(connection).RateLimitKey;
            if (client != null)
            {
                List<ClientConnection> owned = _Sessions.Values.Where(existing => StringComparer.Ordinal.Equals(StateOf(existing).RateLimitKey, client)).OrderBy(existing => existing.LastActivity).ToList();
                for (int i = 0; i <= owned.Count - _MaxSessionsPerClient; i++)
                {
                    RemoveSession(owned[i].SessionId, "evicted");
                    LogMessage($"Removed session {owned[i].SessionId}: its client opened more than MaxSessionsPerClient ({_MaxSessionsPerClient}) sessions");
                }
            }

            if (_Sessions.TryAdd(connection.SessionId, connection))
            {
                connection.TelemetryStart = VoltaicInstruments.SessionOpened(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp);
                // The client learns the session ID from the initialize response, and only then can open a stream that
                // carries notifications, so they cannot overtake the response.
                StateOf(connection).MarkNotificationsReady();
                RaiseClientConnected(connection);
                LogMessage($"MCP session created: {connection.SessionId}");
            }
        }

        /// <summary>
        /// Records the protocol version a successful initialize negotiated for a session, so later
        /// batching and header policy can be keyed on it.
        /// </summary>
        private void RecordNegotiatedVersion(string sessionId, JsonRpcRequest? request, JsonRpcResponse response)
        {
            if (!IsInitializeRequest(request) || response.Result == null) return;

            string? negotiatedVersion = new RpcParameters(VoltaicJsonSerializer.Serialize(response.Result)).GetString("protocolVersion");
            if (!String.IsNullOrEmpty(negotiatedVersion))
            {
                _SessionVersions[sessionId] = negotiatedVersion!;
            }
        }

        /// <summary>
        /// Sets the Mcp-Session-Id header on the response.
        /// </summary>
        private void SetSessionIdHeaders(HttpListenerResponse response, string sessionId)
        {
            response.AddHeader(McpProtocol.SessionIdHeader, sessionId);
        }

        private async Task CleanupSessionsLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    // Checked every half timeout, between 5 and 60 seconds, so a session outlives its timeout by at
                    // most half of it.
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(_SessionTimeoutSeconds / 2, 5, 60)), token).ConfigureAwait(false);

                    DateTime expirationTime = DateTime.UtcNow.AddSeconds(-_SessionTimeoutSeconds);

                    // A session with a request still running is not idle, however long the request takes.
                    List<string> expiredSessions = _Sessions
                        .Where(kvp => kvp.Value.LastActivity < expirationTime && !StateOf(kvp.Value).HasRequestsInFlight)
                        .Select(kvp => kvp.Key)
                        .ToList();

                    foreach (string sessionId in expiredSessions)
                    {
                        // Checked again just before removal, so a request that arrived meanwhile keeps the session.
                        if (!_Sessions.TryGetValue(sessionId, out ClientConnection? candidate)
                            || candidate.LastActivity >= expirationTime || StateOf(candidate).HasRequestsInFlight)
                        {
                            continue;
                        }

                        RemoveSession(sessionId, "expired");
                        LogMessage($"Expired session: {sessionId}");
                    }

                    // Stream logs whose session ended while a stream was being opened.
                    foreach (string orphan in _SseStreams.Keys.Where(id => !_Sessions.ContainsKey(id)).ToList())
                    {
                        _SseStreams.TryRemove(orphan, out SseSessionStreams? _);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogMessage($"Session cleanup error: {ex.Message}");
                }
            }
        }
    }
}
