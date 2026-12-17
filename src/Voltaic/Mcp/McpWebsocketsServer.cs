namespace Voltaic.Mcp
{
    using Voltaic.Core;
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    /// <summary>
    /// Provides a WebSocket-based MCP (Model Context Protocol) server implementation.
    /// Supports bidirectional communication over WebSocket connections with full JSON-RPC 2.0 support.
    /// </summary>
    public partial class McpWebsocketsServer : IDisposable
    {
        /// <summary>
        /// Gets or sets the maximum size in bytes of one received message, however it is fragmented; a larger message
        /// closes the connection with status 1009 (message too big). Default is 1 MB (1048576 bytes). Minimum is 4096 bytes.
        /// </summary>
        public int MaxMessageSize
        {
            get => _MaxMessageSize;
            set
            {
                if (value < 4096) throw new ArgumentOutOfRangeException(nameof(value), "Maximum message size must be at least 4096 bytes");
                _MaxMessageSize = value;
            }
        }

        /// <summary>
        /// Gets or sets the WebSocket keep-alive interval in seconds.
        /// Default is 30 seconds. Set to 0 to disable keep-alive.
        /// </summary>
        public int KeepAliveIntervalSeconds
        {
            get => _KeepAliveIntervalSeconds;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "Keep-alive interval cannot be negative");
                _KeepAliveIntervalSeconds = value;
            }
        }

        /// <summary>
        /// Gets or sets the maximum number of notifications that can be queued per client connection.
        /// When the limit is reached, oldest notifications are discarded.
        /// Default is 100 notifications. Minimum is 1.
        /// This value is applied to new client connections when they are established.
        /// </summary>
        public int MaxQueueSize
        {
            get => _MaxQueueSize;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(value), "Max queue size must be at least 1");
                _MaxQueueSize = value;
            }
        }

        /// <summary>
        /// Gets the cancellation token source for the server.
        /// </summary>
        public CancellationTokenSource? TokenSource
        {
            get => _TokenSource;
        }

        /// <summary>
        /// Gets or sets an optional asynchronous authentication handler, the same delegate type as
        /// <see cref="McpHttpServer.AuthenticationHandler"/>. It is invoked with the WebSocket upgrade request, so
        /// it can check <c>Authorization</c>, API-key headers, the query string, or client certificates. When it
        /// returns a result with <see cref="AuthenticationResult.IsAuthenticated"/> false, the upgrade is refused
        /// with <see cref="AuthenticationResult.StatusCode"/>, <see cref="AuthenticationResult.Headers"/> (for
        /// example <c>WWW-Authenticate</c>), and <see cref="AuthenticationResult.ErrorMessage"/>. When it
        /// succeeds, the caller is stored in <see cref="ClientConnection.Caller"/> and is the ambient
        /// <see cref="RpcCallContext.Current"/> for every request on that socket, including the
        /// <see cref="RpcCallContext"/> handler overloads. Default is null, which accepts every upgrade that
        /// passes the origin and loopback checks.
        /// </summary>
        public Func<HttpListenerRequest, Task<AuthenticationResult>>? AuthenticationHandler
        {
            get => _AuthenticationHandler;
            set => _AuthenticationHandler = value;
        }

        /// <summary>
        /// Gets or sets the policy that decides which browser origins may open a socket. Browsers do not apply
        /// CORS to WebSockets, so this check is the defence against cross-site WebSocket hijacking. An upgrade
        /// whose <c>Origin</c> the policy rejects receives HTTP 403 before authentication. The default allows
        /// upgrades without an <c>Origin</c> header (non-browser clients) and loopback origins.
        /// Setting null restores the default policy.
        /// </summary>
        public OriginPolicy OriginPolicy
        {
            get => _OriginPolicy;
            set => _OriginPolicy = value ?? new OriginPolicy();
        }

        /// <summary>
        /// Gets or sets whether only loopback clients are served. When true, an upgrade request whose remote
        /// address is not loopback receives HTTP 403. Default is true when the server is constructed with a
        /// loopback host name (<c>localhost</c>, <c>127.x.x.x</c>, or <c>::1</c>) and false otherwise. On Windows
        /// a <c>localhost</c> prefix is served on every interface and routed by the spoofable <c>Host</c> header,
        /// so this check is what keeps such a server local.
        /// </summary>
        public bool RestrictToLoopbackClients
        {
            get => _RestrictToLoopbackClients;
            set => _RestrictToLoopbackClients = value;
        }

        /// <summary>
        /// Occurs when a log message is generated.
        /// </summary>
        public event EventHandler<string>? Log;

        /// <summary>
        /// Occurs when a client connects to the server.
        /// </summary>
        public event EventHandler<ClientConnection>? ClientConnected;

        /// <summary>
        /// Occurs when a client disconnects from the server.
        /// </summary>
        public event EventHandler<ClientConnection>? ClientDisconnected;

        /// <summary>
        /// Occurs when a JSON-RPC request is received from a client.
        /// </summary>
        public event EventHandler<JsonRpcRequestEventArgs>? RequestReceived;

        /// <summary>
        /// Occurs when a JSON-RPC response is sent to a client.
        /// </summary>
        public event EventHandler<JsonRpcResponseEventArgs>? ResponseSent;

        private readonly string _Hostname;
        private readonly int _Port;
        private readonly string _Path;
        private HttpListener? _Listener;
        private CancellationTokenSource? _TokenSource;
        private readonly ConcurrentDictionary<string, ClientConnection> _Clients;
        private readonly Dictionary<string, Func<RpcParameters?, CancellationToken, Task<object>>> _Methods;
        private readonly McpEndpoint _Endpoint;
        private readonly McpMessageProcessor _Processor;
        private int _ClientIdCounter = 0;
        private int _MaxMessageSize = 1048576; // 1 MB
        private int _KeepAliveIntervalSeconds = 30;
        private int _MaxQueueSize = 100;
        private volatile bool _IsStopping = false;
        private bool _IsDisposed = false;
        private Func<HttpListenerRequest, Task<AuthenticationResult>>? _AuthenticationHandler;
        private OriginPolicy _OriginPolicy = new OriginPolicy();
        private bool _RestrictToLoopbackClients;

        /// <summary>
        /// Obsolete and has no effect. <c>initialize</c> must name a protocol version (a request without one gets
        /// <c>-32602</c>), so there is no version to fall back to; negotiation is capped by
        /// <see cref="MaximumHandshakeProtocolVersion"/>. The value is stored and returned for compatibility. Default is
        /// <see cref="McpProtocol.LatestProtocolVersion"/>; setting null restores the default.
        /// </summary>
        [Obsolete("initialize must name a protocol version, so this setting has no effect. Use MaximumHandshakeProtocolVersion to cap negotiation.")]
        public string ProtocolVersion
        {
            get => _Endpoint.ProtocolVersion;
            set => _Endpoint.ProtocolVersion = value ?? McpProtocol.LatestProtocolVersion;
        }

        /// <summary>
        /// Gets or sets whether the message of an exception thrown by a tool handler is shown to the client. A handler
        /// exception becomes a tool result with <c>isError</c> set to true (a tool execution error the model can read).
        /// When false (the default), the text is a generic "Tool '&lt;name&gt;' failed because of an internal error." so
        /// internal details (connection strings, paths, host names) are not sent, as the MCP security considerations
        /// require tool outputs to be sanitized; when true, the text is "Tool '&lt;name&gt;' failed: &lt;message&gt;". The
        /// message of a <see cref="McpToolException"/> is always shown, and the exception type and message are always
        /// written to the <c>Log</c> event. <see cref="McpProtocolException"/> is sent as a JSON-RPC error instead.
        /// </summary>
        public bool IncludeToolExceptionMessages
        {
            get => _Endpoint.IncludeToolExceptionMessages;
            set => _Endpoint.IncludeToolExceptionMessages = value;
        }

        /// <summary>
        /// Gets or sets a function that answers a <c>tools/call</c> for a name that is not registered, for example to
        /// point the model at the new name of a renamed tool. MCP clients cache tool lists and models repeat names from
        /// earlier in a conversation, so such calls arrive whenever the tool list changes. When null (the default), or
        /// when the function returns null, the client gets the JSON-RPC error <c>-32602</c> (tool not found). A returned
        /// result is sent as a registered tool's result would be; set <see cref="McpToolCallResult.IsError"/> when the
        /// call did not do what the model asked. Exceptions, cancellation, <see cref="McpToolCallContext.Current"/>, and
        /// <see cref="RateLimits"/> also apply as they do to a registered tool. Registered tools never reach the function,
        /// and <c>tools/list</c> does not change. Called concurrently, so it must be thread-safe; changing the property
        /// affects later calls only.
        /// </summary>
        public Func<McpUnknownToolCall, CancellationToken, Task<McpToolCallResult?>>? UnknownToolHandler
        {
            get => _Endpoint.UnknownToolHandler;
            set => _Endpoint.UnknownToolHandler = value;
        }

        /// <summary>
        /// Gets or sets the newest protocol revision the server agrees to during an <c>initialize</c>
        /// handshake. A client that requests a newer revision, or a stateless-era revision such as
        /// <c>2026-07-28</c> (which defines no <c>initialize</c> request and no sessions), is answered with
        /// this value, following the MCP rule that a server responds with a version it supports.
        /// Default is <see cref="McpProtocol.NewestHandshakeProtocolVersion"/> (currently <c>2025-11-25</c>).
        /// Lower it to pin clients to an older revision. Setting null restores the default.
        /// Set this before the server starts accepting requests; it is not synchronized with in-flight
        /// handshakes.
        /// </summary>
        /// <exception cref="ArgumentException">Thrown when the value is not a supported handshake-era revision (for example <c>2026-07-28</c> or an unknown version).</exception>
        public string MaximumHandshakeProtocolVersion
        {
            get => _Endpoint.MaximumHandshakeProtocolVersion;
            set
            {
                string version = value ?? McpProtocol.NewestHandshakeProtocolVersion;
                if (!McpProtocol.IsHandshakeVersion(version))
                {
                    throw new ArgumentException(
                        $"'{version}' is not a supported handshake-era MCP protocol revision. Supported handshake-era revisions: {String.Join(", ", McpProtocol.SupportedVersions.Where(info => info.Era == McpProtocolEra.Handshake).Select(info => info.Version))}.",
                        nameof(value));
                }

                _Endpoint.MaximumHandshakeProtocolVersion = version;
            }
        }

        /// <summary>
        /// Gets or sets the server name for MCP serverInfo.
        /// Default is "Voltaic.Mcp.WebSocketsServer".
        /// </summary>
        public string ServerName
        {
            get => _Endpoint.ServerName;
            set => _Endpoint.ServerName = value ?? "Voltaic.Mcp.WebSocketsServer";
        }

        /// <summary>
        /// Gets or sets the server version for MCP serverInfo.
        /// Default is "1.0.0".
        /// </summary>
        public string ServerVersion
        {
            get => _Endpoint.ServerVersion;
            set => _Endpoint.ServerVersion = value ?? "1.0.0";
        }

        /// <summary>
        /// Gets or sets optional natural-language instructions describing how to use the server, returned in the
        /// <c>initialize</c> result and by <c>server/discover</c> (2026-07-28). Null (the default) omits them.
        /// </summary>
        public string? ServerInstructions
        {
            get => _Endpoint.ServerInstructions;
            set => _Endpoint.ServerInstructions = value;
        }

        /// <summary>
        /// Gets or sets how many items one page of <c>tools/list</c>, <c>resources/list</c>,
        /// <c>resources/templates/list</c>, or <c>prompts/list</c> returns before a <c>nextCursor</c> is issued.
        /// Default is 100. Minimum is 1.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is less than 1.</exception>
        public int PageSize
        {
            get => _Endpoint.PageSize;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(value), "PageSize must be at least 1.");
                _Endpoint.PageSize = value;
            }
        }

        /// <summary>
        /// Gets the per-client rate limits for tool calls, completions, and log messages (MCP requires servers to
        /// rate-limit tool invocations and completions). Change its properties to adjust them; 0 disables a limit.
        /// Never null.
        /// </summary>
        public McpRateLimits RateLimits => _Endpoint.RateLimits;

        /// <summary>
        /// Gets or sets the minimum interval, in milliseconds, between progress notifications sent for one request
        /// (MCP: senders should rate-limit progress). An update that follows the previous one sooner is not sent, except
        /// the final one (progress equal to the total). Default is 20. 0 sends every update. Maximum is 60000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 0 to 60000.</exception>
        public int ProgressIntervalMs
        {
            get => _Endpoint.ProgressIntervalMs;
            set
            {
                if (value < 0 || value > 60000) throw new ArgumentOutOfRangeException(nameof(value), "ProgressIntervalMs must be between 0 and 60000.");
                _Endpoint.ProgressIntervalMs = value;
            }
        }

        /// <summary>
        /// Gets or sets how often the server pings each client that completed <c>initialize</c>, in milliseconds, to
        /// check that the connection is healthy (MCP ping utility); a ping that is not answered within
        /// <see cref="PingTimeoutMs"/> is logged. Default is 30000. 0 disables pinging. Maximum is 3600000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 0 to 3600000.</exception>
        public int PingIntervalMs
        {
            get => _Endpoint.PingIntervalMs;
            set
            {
                if (value < 0 || value > 3600000) throw new ArgumentOutOfRangeException(nameof(value), "PingIntervalMs must be between 0 and 3600000.");
                _Endpoint.PingIntervalMs = value;
            }
        }

        /// <summary>
        /// Gets or sets how long the server waits for a client to answer its ping, in milliseconds. Default is 10000.
        /// Minimum is 100; maximum is 600000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 100 to 600000.</exception>
        public int PingTimeoutMs
        {
            get => _Endpoint.PingTimeoutMs;
            set
            {
                if (value < 100 || value > 600000) throw new ArgumentOutOfRangeException(nameof(value), "PingTimeoutMs must be between 100 and 600000.");
                _Endpoint.PingTimeoutMs = value;
            }
        }

        /// <summary>
        /// Gets or sets how many consecutive pings a client may leave unanswered before the server treats the
        /// connection as failed and closes it (MCP: ping timeouts are connection failures). Default is 1. 0 only logs
        /// unanswered pings. Maximum is 100.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 0 to 100.</exception>
        public int PingFailureThreshold
        {
            get => _Endpoint.PingFailureThreshold;
            set
            {
                if (value < 0 || value > 100) throw new ArgumentOutOfRangeException(nameof(value), "PingFailureThreshold must be between 0 and 100.");
                _Endpoint.PingFailureThreshold = value;
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="McpWebsocketsServer"/> class.
        /// </summary>
        /// <param name="hostname">The hostname to listen on. Use <c>*</c> or <c>+</c> for all interfaces (requires admin or root privileges). A loopback name (<c>localhost</c>, <c>127.0.0.1</c>, <c>::1</c>) serves loopback clients only; see <see cref="RestrictToLoopbackClients"/>.</param>
        /// <param name="port">The port number to listen on. Must be between 0 and 65535.</param>
        /// <param name="path">The URL path for WebSocket connections. Default is "/mcp".</param>
        /// <param name="includeDiagnosticTools">
        /// True to also publish the diagnostic tools <c>echo</c> and <c>getTime</c> in <c>tools/list</c>.
        /// Default is false, so the server publishes only the tools the application registers. The MCP protocol
        /// methods (<c>initialize</c>, <c>ping</c>, <c>tools/*</c>, <c>resources/*</c>, <c>prompts/*</c>, and so on)
        /// are always registered regardless of this value.
        /// </param>
        /// <exception cref="ArgumentNullException">Thrown when the hostname is null or empty.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the port is invalid.</exception>
        public McpWebsocketsServer(string hostname, int port, string path = "/mcp", bool includeDiagnosticTools = false)
        {
            if (String.IsNullOrEmpty(hostname)) throw new ArgumentNullException(nameof(hostname));
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));

            _Hostname = hostname;
            _Port = port;
            _RestrictToLoopbackClients = LoopbackAddresses.IsLoopbackHostname(hostname);
            _Path = String.IsNullOrEmpty(path) ? "/mcp" : path;
            _Clients = new ConcurrentDictionary<string, ClientConnection>();
            _Methods = new Dictionary<string, Func<RpcParameters?, CancellationToken, Task<object>>>();
            _Endpoint = new McpEndpoint("Voltaic.Mcp.WebSocketsServer");
            _Endpoint.ErrorLog = LogMessage;
            // Registration changes are announced to initialized clients (notifications/{kind}/list_changed).
            _Endpoint.ListChanged = kind =>
            {
                if (!_Endpoint.SupportsListChangedNotifications) return;
                _ = McpServerNotifications.ListChangedAsync(_Endpoint.Subscriptions, Sessions(), "notifications/" + kind + "/list_changed", CancellationToken.None);
            };
            _Processor = new McpMessageProcessor(_Endpoint, _Methods, LogMessage, VoltaicTelemetryNames.TransportWebSocket)
            {
                RequestReceived = (request, session) =>
                {
                    if (session.Owner is ClientConnection client) RaiseRequestReceived(new ServerPendingRequest(request.Id, client, request));
                },
                ResponseProduced = (request, response, session) =>
                {
                    if (session.Owner is ClientConnection client && request != null) RaiseResponseSent(new ServerPendingRequest(request.Id, client, request), response);
                }
            };

            RegisterProtocolMethods();
            if (includeDiagnosticTools) RegisterDiagnosticTools();
        }

        /// <summary>
        /// Starts the WebSocket server and begins listening for client connections asynchronously.
        /// This method will continue running until Stop() is called or the cancellation token is triggered.
        /// </summary>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the server is already running.</exception>
        /// <exception cref="HttpListenerException">Thrown when the listener cannot start, for example because the port is in use or the host name needs a permission this process lacks.</exception>
        public async Task StartAsync(CancellationToken token = default)
        {
            if (_Listener?.IsListening == true) throw new InvalidOperationException("Server is already started.");
            HttpListener listener = new HttpListener();
            try
            {
                listener.Prefixes.Add($"http://{_Hostname}:{_Port}{_Path}/");
                listener.Start();
            }
            catch (Exception ex)
            {
                LogMessage($"Server could not start: {ex.Message}");
                listener.Close();
                throw;
            }

            _Listener = listener;
            try
            {
                _TokenSource = CancellationTokenSource.CreateLinkedTokenSource(token);

                LogMessage($"WebSocket server started on port {_Port} at path {_Path}");

                while (!_TokenSource.Token.IsCancellationRequested)
                {
                    HttpListenerContext? context = await AcceptContextAsync(_TokenSource.Token).ConfigureAwait(false);
                    if (context != null)
                    {
                        _ = Task.Run(() => HandleClientAsync(context, _TokenSource.Token));
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"Server error: {ex.Message}");
            }
        }

        /// <summary>
        /// Stops the server and disconnects all clients gracefully.
        /// </summary>
        public void Stop()
        {
            if (_IsStopping) return;
            _IsStopping = true;

            // Open subscriptions/listen streams end gracefully, with their completion results, before the connections close.
            _Endpoint.Subscriptions.CloseAllAndWait(TimeSpan.FromSeconds(1));
            _TokenSource?.Cancel();

            foreach (ClientConnection client in _Clients.Values)
            {
                client.Dispose();
            }
            _Clients.Clear();

            try
            {
                if (_Listener != null && _Listener.IsListening)
                {
                    _Listener.Stop();
                }
            }
            catch
            {
                // Ignore errors during stop
            }

            LogMessage("Server stopped");
        }

        /// <summary>
        /// Releases all resources used by the <see cref="McpWebsocketsServer"/>.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases the unmanaged resources used by the <see cref="McpWebsocketsServer"/> and optionally releases the managed resources.
        /// </summary>
        /// <param name="disposing">True to release both managed and unmanaged resources; false to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_IsDisposed)
            {
                _IsDisposed = true;

                if (disposing)
                {
                    Stop();
                    _Endpoint.Clear();
                    _TokenSource?.Dispose();
                    ((IDisposable?)_Listener)?.Dispose();
                }
            }
        }

        private void RaiseClientConnected(ClientConnection client)
        {
            // Invoke each handler individually to ensure exception isolation
            if (ClientConnected != null)
            {
                foreach (Delegate handler in ClientConnected.GetInvocationList())
                {
                    try
                    {
                        ((EventHandler<ClientConnection>)handler)(this, client);
                    }
                    catch
                    {
                        // Swallow exceptions in event handlers to prevent cascading failures
                    }
                }
            }
        }

        private void RaiseClientDisconnected(ClientConnection client)
        {
            // Invoke each handler individually to ensure exception isolation
            if (ClientDisconnected != null)
            {
                foreach (Delegate handler in ClientDisconnected.GetInvocationList())
                {
                    try
                    {
                        ((EventHandler<ClientConnection>)handler)(this, client);
                    }
                    catch
                    {
                        // Swallow exceptions in event handlers to prevent cascading failures
                    }
                }
            }
        }

        private void RaiseRequestReceived(ServerPendingRequest pendingRequest)
        {
            // Invoke each handler individually to ensure exception isolation
            if (RequestReceived != null)
            {
                JsonRpcRequestEventArgs eventArgs = new JsonRpcRequestEventArgs(pendingRequest);
                foreach (Delegate handler in RequestReceived.GetInvocationList())
                {
                    try
                    {
                        ((EventHandler<JsonRpcRequestEventArgs>)handler)(this, eventArgs);
                    }
                    catch
                    {
                        // Swallow exceptions in event handlers to prevent cascading failures
                    }
                }
            }
        }

        private void RaiseResponseSent(ServerPendingRequest pendingRequest, JsonRpcResponse response)
        {
            // Invoke each handler individually to ensure exception isolation
            if (ResponseSent != null)
            {
                JsonRpcResponseEventArgs eventArgs = new JsonRpcResponseEventArgs(pendingRequest, response);
                foreach (Delegate handler in ResponseSent.GetInvocationList())
                {
                    try
                    {
                        ((EventHandler<JsonRpcResponseEventArgs>)handler)(this, eventArgs);
                    }
                    catch
                    {
                        // Swallow exceptions in event handlers to prevent cascading failures
                    }
                }
            }
        }

        private void LogMessage(string message)
        {
            string formattedMessage = $"[{DateTime.UtcNow:HH:mm:ss.fffZ}] {message}";

            // Invoke each handler individually to ensure exception isolation
            if (Log != null)
            {
                foreach (Delegate handler in Log.GetInvocationList())
                {
                    try
                    {
                        ((EventHandler<string>)handler)(this, formattedMessage);
                    }
                    catch
                    {
                        // Swallow exceptions in log handlers to prevent cascading failures
                    }
                }
            }
        }
    }
}
