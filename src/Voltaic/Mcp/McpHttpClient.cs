namespace Voltaic.Mcp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    /// <summary>
    /// Provides an HTTP-based MCP (Model Context Protocol) client implementation.
    /// Supports JSON-RPC 2.0 over HTTP with Server-Sent Events (SSE) for server-to-client messages.
    /// <para>
    /// Requests the server sends to the client over a session (on the GET stream or on a POST response stream) are
    /// always answered by POSTing the JSON-RPC response back to the endpoint: <c>ping</c> with an empty result
    /// (<c>{}</c>), as the MCP specification requires of both parties, other methods by handlers registered with
    /// <see cref="RegisterRequestHandler"/>, and anything else with <c>-32601</c> (method not found). The stateless
    /// 2026-07-28 revision forbids server requests on streams (servers use Multi Round-Trip Requests instead), so
    /// they are logged and ignored in stateless mode.
    /// </para>
    /// <para>
    /// SSE streams are parsed per the event stream rules: event IDs are tracked, empty priming events are skipped,
    /// and a stream the server closes is reopened (when <see cref="AutoReconnectSse"/> is true) with
    /// <c>Last-Event-ID</c> after the server's <c>retry</c> interval or <see cref="SseReconnectDelayMs"/>. A POST
    /// response stream that ends before its response is resumed the same way with a GET request.
    /// </para>
    /// </summary>
    public partial class McpHttpClient : IDisposable
    {
        /// <summary>
        /// Gets the session ID assigned by the server.
        /// This ID is used to correlate requests and receive notifications via SSE.
        /// </summary>
        public string? SessionId { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the client is currently connected to a server.
        /// A client is considered connected if it has a valid session ID.
        /// </summary>
        public bool IsConnected => !String.IsNullOrEmpty(SessionId);

        /// <summary>
        /// Gets a value indicating whether the SSE (Server-Sent Events) connection is active.
        /// </summary>
        public bool IsSseConnected => _IsSseConnected;

        /// <summary>
        /// Gets or sets the MCP protocol version. <see cref="ConnectAsync"/> and <see cref="ConnectStreamableAsync"/>
        /// request this version in <c>initialize</c> and replace it with the version the server negotiates;
        /// it is then sent in the <c>MCP-Protocol-Version</c> header of every request in the session.
        /// Default is <see cref="McpProtocol.LatestProtocolVersion"/>. Setting null or whitespace restores the default.
        /// Every new handshake requests the version last set (a stateless-era version requests the newest handshake
        /// version), never one negotiated with an earlier server.
        /// </summary>
        public string ProtocolVersion
        {
            get => _ProtocolVersion;
            set
            {
                _ProtocolVersion = String.IsNullOrWhiteSpace(value) ? McpProtocol.LatestProtocolVersion : value;
                _RequestedProtocolVersion = _ProtocolVersion;
            }
        }

        /// <summary>
        /// Gets or sets the client name reported in the <c>clientInfo</c> of the <c>initialize</c> handshake
        /// and in the <c>_meta</c> client info of stateless (2026-07-28) requests.
        /// Default is <c>Voltaic.Mcp.HttpClient</c>.
        /// </summary>
        public string ClientName
        {
            get => _ClientName;
            set => _ClientName = String.IsNullOrWhiteSpace(value) ? "Voltaic.Mcp.HttpClient" : value;
        }

        /// <summary>
        /// Gets or sets the client version reported in the <c>clientInfo</c> of the <c>initialize</c> handshake
        /// and in the <c>_meta</c> client info of stateless (2026-07-28) requests. Default is <c>1.0.0</c>.
        /// </summary>
        public string ClientVersion
        {
            get => _ClientVersion;
            set => _ClientVersion = String.IsNullOrWhiteSpace(value) ? "1.0.0" : value;
        }

        /// <summary>
        /// Gets or sets the minimum interval, in milliseconds, between progress notifications for one request that reach
        /// <see cref="NotificationReceived"/>; faster updates are held back, and the latest held-back update is raised just
        /// before the request's response, so the last update always arrives. An update with progress equal to the total
        /// always passes. Progress for a token that no request in flight carries is always dropped. Default is 20. 0 delivers
        /// every update. Maximum is 60000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 0 to 60000.</exception>
        public int ProgressIntervalMs
        {
            get => _ProgressTracker.MinIntervalMs;
            set => _ProgressTracker.MinIntervalMs = value;
        }

        /// <summary>
        /// Gets or sets how often the client pings the server after <c>initialize</c>, in milliseconds, to check that
        /// the connection is healthy (MCP ping utility); a ping that is not answered within <see cref="PingTimeoutMs"/>
        /// is logged. Default is 30000. 0 disables pinging. Maximum is 3600000. Takes effect at the next
        /// <c>initialize</c>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 0 to 3600000.</exception>
        public int PingIntervalMs
        {
            get => _PingIntervalMs;
            set
            {
                if (value < 0 || value > 3600000) throw new ArgumentOutOfRangeException(nameof(value), "PingIntervalMs must be between 0 and 3600000.");
                _PingIntervalMs = value;
            }
        }

        /// <summary>
        /// Gets or sets how long the client waits for the server to answer its periodic ping, in milliseconds. Default
        /// is 10000. Minimum is 100; maximum is 600000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 100 to 600000.</exception>
        public int PingTimeoutMs
        {
            get => _PingTimeoutMs;
            set
            {
                if (value < 100 || value > 600000) throw new ArgumentOutOfRangeException(nameof(value), "PingTimeoutMs must be between 100 and 600000.");
                _PingTimeoutMs = value;
            }
        }

        /// <summary>
        /// Gets or sets how many consecutive pings the server may leave unanswered before the client treats the
        /// connection as failed and disconnects (MCP: ping timeouts are connection failures). Default is 1. 0 only logs
        /// unanswered pings. Maximum is 100.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 0 to 100.</exception>
        public int PingFailureThreshold
        {
            get => _PingFailureThreshold;
            set
            {
                if (value < 0 || value > 100) throw new ArgumentOutOfRangeException(nameof(value), "PingFailureThreshold must be between 0 and 100.");
                _PingFailureThreshold = value;
            }
        }

        /// <summary>
        /// Gets a value indicating whether the client is operating in the stateless (2026-07-28)
        /// mode established by <see cref="ConnectStatelessAsync"/>.
        /// </summary>
        public bool IsStateless => _Stateless;

        /// <summary>
        /// Gets or sets the request timeout in milliseconds.
        /// Default is 30000 (30 seconds). Minimum is 1000 (1 second).
        /// </summary>
        public int RequestTimeoutMs
        {
            get => _RequestTimeoutMs;
            set
            {
                if (value < 1000) throw new ArgumentOutOfRangeException(nameof(value), "Request timeout must be at least 1000ms");
                _RequestTimeoutMs = value;
            }
        }

        /// <summary>
        /// Gets or sets whether SSE streams the server closes, or that fail after opening, are reopened with
        /// <c>Last-Event-ID</c>, as the MCP Streamable HTTP transport (2025-03-26 to 2025-11-25) expects clients to do.
        /// Default is true. When false, the GET stream ends when the server closes it and an interrupted POST response
        /// stream is not resumed.
        /// </summary>
        public bool AutoReconnectSse { get; set; } = true;

        /// <summary>
        /// Gets or sets the maximum size in bytes of one message received from the server: a JSON response body, or one
        /// SSE line or event. A larger message fails the call (or ends the stream) with an <see cref="IOException"/>.
        /// Default is 16 MiB (16777216 bytes). Minimum is 4096 bytes.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 4096.</exception>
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
        /// Gets or sets the delay in milliseconds before reopening an SSE stream when the server has not sent a
        /// <c>retry</c> value. A server-supplied <c>retry</c> value always takes precedence. Default is 1000.
        /// Minimum is 0; maximum is 600000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 0 to 600000.</exception>
        public int SseReconnectDelayMs
        {
            get => _SseReconnectDelayMs;
            set
            {
                if (value < 0 || value > 600000) throw new ArgumentOutOfRangeException(nameof(value), "SSE reconnect delay must be between 0 and 600000 ms.");
                _SseReconnectDelayMs = value;
            }
        }

        /// <summary>
        /// Gets or sets how many consecutive failed attempts to open an SSE stream are made before giving up. A
        /// successful connection resets the count. An HTTP 4xx answer (for example 404 for an expired session or 405
        /// for a server without a GET stream) stops reconnecting immediately. Default is 5. Minimum is 0.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set below 0.</exception>
        public int SseMaxReconnectAttempts
        {
            get => _SseMaxReconnectAttempts;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "SSE reconnect attempts must be 0 or more.");
                _SseMaxReconnectAttempts = value;
            }
        }

        /// <summary>
        /// Gets additional client capabilities to declare in <c>initialize</c> and in the <c>clientCapabilities</c> of
        /// stateless requests, merged with the capabilities implied by registered request handlers (<c>roots</c>,
        /// <c>sampling</c>, <c>elicitation</c>). For example, add <c>elicitation</c> when
        /// <see cref="CallToolStatelessAsync"/> answers elicitation input requests through its callback. Never null.
        /// Change it before connecting.
        /// </summary>
        public Dictionary<string, object?> ClientCapabilities { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);

        /// <summary>
        /// Occurs when a log message is generated.
        /// </summary>
        public event EventHandler<string>? Log;

        /// <summary>
        /// Occurs when a notification (a message with a method and no ID) is received from the server via SSE.
        /// </summary>
        public event EventHandler<JsonRpcRequest>? NotificationReceived;

        /// <summary>
        /// Occurs when the client successfully connects to a server.
        /// </summary>
        public event EventHandler<ClientConnectedEventArgs>? Connected;

        /// <summary>
        /// Occurs when the client disconnects from the server.
        /// </summary>
        public event EventHandler<ClientDisconnectedEventArgs>? Disconnected;

        /// <summary>
        /// Occurs when a request is sent to the server.
        /// </summary>
        public event EventHandler<RequestSentEventArgs>? RequestSent;

        /// <summary>
        /// Occurs when a response is received from the server.
        /// </summary>
        public event EventHandler<ResponseReceivedEventArgs>? ResponseReceived;

        private HttpClient? _HttpClient;
        private readonly Dictionary<string, string> _RequestHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private string? _BaseUrl;
        private string? _RpcUrl;
        private string? _EventsUrl;
        private CancellationTokenSource? _SseTokenSource;
        private Task? _SseTask;
        private bool _IsSseConnected = false;
        private bool _Stateless = false;
        private string _ClientName = "Voltaic.Mcp.HttpClient";
        private string _ClientVersion = "1.0.0";
        private string _ProtocolVersion = McpProtocol.LatestProtocolVersion;
        private string _RequestedProtocolVersion = McpProtocol.LatestProtocolVersion;

        private int _RequestTimeoutMs = 30000;
        private bool _IsDisposed = false;
        private DateTime _ConnectedUtc;
        private int _SseReconnectDelayMs = 1000;
        private int _SseMaxReconnectAttempts = 5;
        private string? _SseLastEventId;
        private int _MaxMessageSize = 16 * 1024 * 1024;
        private int? _SseRetryMs;
        private bool _HandshakeComplete;
        private bool _Streamable;
        private readonly SemaphoreSlim _RecoverLock = new SemaphoreSlim(1, 1);
        private bool _AutoNegotiate = true;
        private int _PingIntervalMs = 30000;
        private int _PingTimeoutMs = 10000;
        private int _PingFailureThreshold = 1;
        private McpPinger? _Pinger;
        private bool _SseWanted;
        private readonly ClientRequestDispatcher _RequestDispatcher = new ClientRequestDispatcher { AnswersPing = true, TelemetryProtocol = VoltaicTelemetryNames.ProtocolMcp, TelemetryTransport = VoltaicTelemetryNames.TransportHttp };
        private readonly ProgressTracker _ProgressTracker = new ProgressTracker { Enabled = true };
        private CancellationTokenSource _ServerRequestTokenSource = new CancellationTokenSource();
        private readonly ConcurrentDictionary<string, List<McpHeaderParameter>> _ToolHeaderParameters = new ConcurrentDictionary<string, List<McpHeaderParameter>>(StringComparer.Ordinal);

        /// <summary>
        /// Initializes a new instance of the <see cref="McpHttpClient"/> class with a default <see cref="HttpClient"/>,
        /// which follows redirects and connects to whatever address DNS returns.
        /// </summary>
        public McpHttpClient()
        {
            VoltaicInstruments.EnsureCreated();
            _HttpClient = new HttpClient();
            _RequestDispatcher.Log = LogMessage;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="McpHttpClient"/> class that sends every request (the JSON-RPC
        /// POSTs, the SSE GET stream, stateless calls, <c>subscriptions/listen</c>, replies to server requests, session
        /// DELETE, and reconnects) through <paramref name="handler"/>. Use it to control redirects, proxies,
        /// certificates, or the connection itself, for example a <see cref="SocketsHttpHandler"/> with
        /// <see cref="SocketsHttpHandler.AllowAutoRedirect"/> set to false and a
        /// <see cref="SocketsHttpHandler.ConnectCallback"/> that refuses some addresses, so that a URL from a caller you
        /// do not fully trust cannot reach internal addresses through a redirect or DNS rebinding.
        /// Voltaic never changes the handler's settings. The <see cref="HttpClient"/> wrapping the handler is still owned
        /// by this client, so headers set with <see cref="SetRequestHeader"/> never reach other users of the handler,
        /// and one handler can be shared by several clients (pass false for <paramref name="disposeHandler"/>).
        /// </summary>
        /// <param name="handler">Handler for every request this client sends. Must not be null.</param>
        /// <param name="disposeHandler">True (the default) to dispose <paramref name="handler"/> when this client is disposed; false to leave it usable.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="handler"/> is null.</exception>
        public McpHttpClient(HttpMessageHandler handler, bool disposeHandler = true)
        {
            ArgumentNullException.ThrowIfNull(handler);
            VoltaicInstruments.EnsureCreated();
            _HttpClient = new HttpClient(handler, disposeHandler);
            _RequestDispatcher.Log = LogMessage;
        }

        /// <summary>
        /// Sets a default request header that is applied to every HTTP request this client sends — the
        /// JSON-RPC POST requests and the SSE GET stream, including the initial connection handshake.
        /// Use this to attach authentication such as an <c>Authorization: Bearer &lt;token&gt;</c> header
        /// or a custom API-key header (for example <c>X-API-Key</c>). Passing a null or empty
        /// <paramref name="value"/> removes any header previously set under <paramref name="name"/>.
        /// Header names are treated case-insensitively; setting the same name again replaces the previous
        /// value. Call this before <see cref="ConnectStreamableAsync"/> or <see cref="ConnectAsync"/> for
        /// the header to be present on the handshake request.
        /// </summary>
        /// <param name="name">The header name. Must not be null or empty.</param>
        /// <param name="value">The header value, or null or empty to remove the header.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="name"/> is null or empty.</exception>
        public void SetRequestHeader(string name, string? value)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));

            if (String.IsNullOrEmpty(value)) _RequestHeaders.Remove(name);
            else _RequestHeaders[name] = value!;

            if (_HttpClient != null)
            {
                _HttpClient.DefaultRequestHeaders.Remove(name);
                if (!String.IsNullOrEmpty(value))
                    _HttpClient.DefaultRequestHeaders.TryAddWithoutValidation(name, value);
            }
        }

        /// <summary>
        /// Registers the handler for requests the server sends to this client with the given method name, replacing any
        /// previous handler for that method. Registering <c>roots/list</c>, <c>sampling/createMessage</c>, or
        /// <c>elicitation/create</c> before connecting also declares the matching client capability (<c>roots</c>,
        /// <c>sampling</c>, <c>elicitation</c>) in <c>initialize</c>, so servers know they may send those requests. The
        /// handler receives the request parameters (null when the request has none) and a token that is cancelled when
        /// the client disconnects; its return value is sent as the result (null is sent as an empty object). A handler
        /// that throws <see cref="McpProtocolException"/> sends that error; any other exception sends <c>-32603</c>
        /// without its message. Requests for methods without a handler are answered with <c>-32601</c>. <c>ping</c> is
        /// always answered by the client itself. Handlers run concurrently. Thread-safe.
        /// Capabilities are negotiated when connecting (and sent with every stateless request), so register handlers
        /// before calling <see cref="ConnectStreamableAsync"/> or <see cref="ConnectAsync"/>; a handler registered
        /// later still answers requests, but a conforming server will not send them.
        /// </summary>
        /// <param name="method">The method name, compared case-sensitively. Must not be null, empty, or whitespace, and must not be <c>ping</c>.</param>
        /// <param name="handler">The handler. Must not be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="method"/> is null, empty, or whitespace, or <paramref name="handler"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when <paramref name="method"/> is <c>ping</c>.</exception>
        public void RegisterRequestHandler(string method, Func<RpcParameters?, CancellationToken, Task<object?>> handler)
        {
            _RequestDispatcher.Register(method, handler);
        }

        /// <summary>
        /// Removes the handler registered with <see cref="RegisterRequestHandler"/> for a method. Later requests for
        /// that method are answered with <c>-32601</c>. Thread-safe.
        /// </summary>
        /// <param name="method">The method name. Must not be null, empty, or whitespace.</param>
        /// <returns>True when a handler was removed; false when none was registered.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="method"/> is null, empty, or whitespace.</exception>
        public bool UnregisterRequestHandler(string method)
        {
            return _RequestDispatcher.Unregister(method);
        }

        /// <summary>
        /// Asynchronously connects to an HTTP MCP server at the specified base URL using the JSON-RPC
        /// endpoint for requests and the SSE endpoint for notifications.
        /// Performs the MCP handshake: sends <c>initialize</c> (requesting <see cref="ProtocolVersion"/> and
        /// reporting <see cref="ClientName"/> and <see cref="ClientVersion"/>), stores the session ID and the
        /// negotiated protocol version the server returns, then sends <c>notifications/initialized</c>.
        /// </summary>
        /// <param name="baseUrl">The base URL of the server (e.g., "http://localhost:8080").</param>
        /// <param name="rpcPath">The RPC endpoint path. Default is "/rpc".</param>
        /// <param name="eventsPath">The SSE events endpoint path. Default is "/events".</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that represents the asynchronous operation. The task result is true if the connection was successful; otherwise, false.</returns>
        /// <exception cref="ArgumentNullException">Thrown when baseUrl is null or empty.</exception>
        public async Task<bool> ConnectAsync(string baseUrl, string rpcPath = "/rpc", string eventsPath = "/events", CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(baseUrl)) throw new ArgumentNullException(nameof(baseUrl));

            using VoltaicOperation? operation = VoltaicOperation.StartConnect(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp);
            try
            {
                Disconnect();

                _BaseUrl = baseUrl.TrimEnd('/');
                _RpcUrl = $"{_BaseUrl}{rpcPath}";
                _EventsUrl = $"{_BaseUrl}{eventsPath}";
                _Streamable = false;
                await PerformHandshakeAsync(token).ConfigureAwait(false);

                _ConnectedUtc = DateTime.UtcNow;
                LogMessage($"Connected to {baseUrl}");
                RaiseConnected();
                return true;
            }
            catch (Exception ex)
            {
                operation?.Fail(ex);
                LogMessage($"Connection failed: {ex.Message}");
                TryDeleteSession();
                SessionId = null;
                return false;
            }
        }

        /// <summary>
        /// Asynchronously connects to an HTTP MCP server using the Streamable HTTP transport.
        /// Uses a single endpoint path for both RPC (POST) and SSE (GET), with Mcp-Session-Id headers.
        /// Performs the MCP handshake: sends <c>initialize</c> (requesting <see cref="ProtocolVersion"/> and
        /// reporting <see cref="ClientName"/> and <see cref="ClientVersion"/>), stores the session ID and the
        /// negotiated protocol version the server returns, then sends <c>notifications/initialized</c>.
        /// This establishes the RPC/session side of the transport; call <see cref="StartSseAsync(System.Threading.CancellationToken)"/> to start the SSE stream used for notifications.
        /// </summary>
        /// <param name="baseUrl">The base URL of the server (e.g., "http://localhost:7891").</param>
        /// <param name="mcpPath">The MCP endpoint path. Default is "/mcp".</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that represents the asynchronous operation. The task result is true if the connection was successful; otherwise, false.</returns>
        /// <exception cref="ArgumentNullException">Thrown when baseUrl is null or empty.</exception>
        public async Task<bool> ConnectStreamableAsync(string baseUrl, string mcpPath = "/mcp", CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(baseUrl)) throw new ArgumentNullException(nameof(baseUrl));

            using VoltaicOperation? operation = VoltaicOperation.StartConnect(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp);
            try
            {
                Disconnect();

                _BaseUrl = baseUrl.TrimEnd('/');
                _RpcUrl = $"{_BaseUrl}{mcpPath}";
                _EventsUrl = $"{_BaseUrl}{mcpPath}";
                _Streamable = true;
                await PerformHandshakeAsync(token).ConfigureAwait(false);

                _ConnectedUtc = DateTime.UtcNow;
                LogMessage($"Connected to {baseUrl} via Streamable HTTP");
                RaiseConnected();
                return true;
            }
            catch (Exception ex)
            {
                operation?.Fail(ex);
                LogMessage($"Streamable HTTP connection failed: {ex.Message}");
                // A session the handshake opened (for example before the version was rejected) is ended on the server.
                TryDeleteSession();
                SessionId = null;
                return false;
            }
        }

        /// <summary>
        /// Asynchronously sends a JSON-RPC notification to the server.
        /// </summary>
        /// <param name="method">The notification method.</param>
        /// <param name="parameters">The notification parameters. Can be null.</param>
        /// <param name="timeoutMs">The timeout in milliseconds to wait for HTTP acceptance. Default is the value of RequestTimeoutMs property.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the client has not been initialized.</exception>
        public async Task NotifyAsync(string method, object? parameters = null, int timeoutMs = 0, CancellationToken token = default)
        {
            if (_HttpClient == null || String.IsNullOrEmpty(_RpcUrl))
                throw new InvalidOperationException("Client not initialized. Call ConnectAsync first.");

            if (timeoutMs == 0) timeoutMs = _RequestTimeoutMs;

            JsonRpcRequest request = new JsonRpcRequest
            {
                Method = method,
                // In stateless mode (2026-07-28) a notification carries the protocol version and client identity too.
                Params = _Stateless ? BuildStatelessParams(ToParameterMap(parameters)) : parameters
            };

            string requestJson = VoltaicJsonSerializer.Serialize(request);
            LogMessage($"Sending notification: {requestJson}");
            RaiseRequestSent(new RequestSentEventArgs(request));

            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                cts.CancelAfter(timeoutMs);

                string? sentSessionId = SessionId;
                using HttpRequestMessage httpRequest = CreatePostRequest(requestJson);
                if (_Stateless) httpRequest.Headers.TryAddWithoutValidation(McpProtocol.MethodHeader, method);
                HttpResponseMessage httpResponse = await _HttpClient.SendAsync(httpRequest, cts.Token).ConfigureAwait(false);
                if ((int)httpResponse.StatusCode == 404 && !String.IsNullOrEmpty(sentSessionId) && _Streamable)
                {
                    // The session is gone. notifications/initialized is sent by the handshake itself (which may be a
                    // recovery holding the recovery lock), so it starts no recovery. Anything else starts a new session
                    // and is sent again on it, except a cancellation, which refers to a request of the old session.
                    httpResponse.Dispose();
                    if (method == "notifications/initialized") return;
                    bool recovered = await RecoverSessionAsync(sentSessionId, token).ConfigureAwait(false);
                    if (!recovered) throw McpProtocolException.SessionNotFound();

                    if (method == "notifications/cancelled") return;

                    using HttpRequestMessage retry = CreatePostRequest(requestJson);
                    httpResponse = await _HttpClient.SendAsync(retry, cts.Token).ConfigureAwait(false);
                }

                httpResponse.EnsureSuccessStatusCode();
                CaptureSessionId(httpResponse);
            }
        }

        /// <summary>
        /// Disconnects from the server and stops the SSE connection if active.
        /// </summary>
        public void Disconnect()
        {
            _Pinger?.Dispose();
            _Pinger = null;
            CancellationTokenSource previousRequests = Interlocked.Exchange(ref _ServerRequestTokenSource, new CancellationTokenSource());
            previousRequests.Cancel();
            previousRequests.Dispose();

            _HandshakeComplete = false;
            _Stateless = false;
            if (!String.IsNullOrEmpty(SessionId))
            {
                StopSse();
                TryDeleteSession();
                RaiseDisconnected("Client disconnected");
                SessionId = null;
                LogMessage("Disconnected");
            }
        }

        /// <summary>
        /// Releases all resources used by the <see cref="McpHttpClient"/>.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases the unmanaged resources used by the <see cref="McpHttpClient"/> and optionally releases the managed resources.
        /// </summary>
        /// <param name="disposing">True to release both managed and unmanaged resources; false to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_IsDisposed)
            {
                _IsDisposed = true;

                if (disposing)
                {
                    Disconnect();
                    _SseTokenSource?.Dispose();
                    _ServerRequestTokenSource.Dispose();
                    _HttpClient?.Dispose();
                }
            }
        }

        // Ends the Streamable HTTP session on the server (clients SHOULD send DELETE when they no longer need it).
        // A 405 means the server does not allow clients to end sessions; either way the local session is dropped.
        private void TryDeleteSession()
        {
            if (!_Streamable || _HttpClient == null || String.IsNullOrEmpty(_RpcUrl) || String.IsNullOrEmpty(SessionId)) return;
            string sessionId = SessionId!;
            string url = _RpcUrl!;
            HttpClient client = _HttpClient;
            string version = _ProtocolVersion;
            try
            {
                Task.Run(async () =>
                {
                    using CancellationTokenSource timeout = new CancellationTokenSource(2000);
                    using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Delete, url);
                    request.Headers.Add(McpProtocol.SessionIdHeader, sessionId);
                    request.Headers.Add(McpProtocol.ProtocolVersionHeader, version);
                    using HttpResponseMessage response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
                    LogMessage($"Session {sessionId} ended with DELETE (HTTP {(int)response.StatusCode})");
                }).Wait(2500);
            }
            catch (Exception ex)
            {
                LogMessage($"Could not end session {sessionId}: {ex.Message}");
            }
        }

        private async Task PerformHandshakeAsync(CancellationToken token)
        {
            _HandshakeComplete = false;

            // initialize requests the configured version, never one negotiated earlier; a stateless-era version has no
            // initialize, so the newest handshake version stands in for it.
            bool statelessEra = McpProtocol.IsSupportedVersion(_RequestedProtocolVersion) && McpProtocol.GetEra(_RequestedProtocolVersion) == McpProtocolEra.Stateless;
            _ProtocolVersion = statelessEra ? McpProtocol.NewestHandshakeProtocolVersion : _RequestedProtocolVersion;
            Dictionary<string, object?> parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                { "protocolVersion", _ProtocolVersion },
                { "capabilities", BuildClientCapabilities() },
                { "clientInfo", new Dictionary<string, object?>(StringComparer.Ordinal) { { "name", _ClientName }, { "version", _ClientVersion } } }
            };

            JsonRpcResponse response = await CallAsync("initialize", parameters, _RequestTimeoutMs, token).ConfigureAwait(false);
            if (response.Error != null)
            {
                throw new InvalidOperationException($"initialize failed with RPC error {response.Error.Code}: {response.Error.Message}");
            }

            string? negotiatedVersion = response.Result == null
                ? null
                : new RpcParameters(VoltaicJsonSerializer.Serialize(response.Result)).GetString("protocolVersion");
            if (!String.IsNullOrEmpty(negotiatedVersion))
            {
                if (!McpProtocol.IsHandshakeVersion(negotiatedVersion!))
                {
                    throw new InvalidOperationException($"The server negotiated MCP protocol version '{negotiatedVersion}', which this client cannot use for a session.");
                }

                _ProtocolVersion = negotiatedVersion!;
            }

            _HandshakeComplete = true;
            await NotifyAsync("notifications/initialized", null, _RequestTimeoutMs, token).ConfigureAwait(false);

            // Check the connection's health periodically (MCP ping utility).
            _Pinger?.Dispose();
            _Pinger = McpPinger.Start(_PingIntervalMs, async ct =>
            {
                try
                {
                    await PingAsync(_PingTimeoutMs, ct).ConfigureAwait(false);
                    return true;
                }
                catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
                {
                    return false;
                }
            }, LogMessage, () => Task.Run(() => Disconnect()), _PingFailureThreshold);
        }

        // Declares the client capabilities whose requests have handlers, so servers know they may send them, limited to
        // those the requested protocol version defines.
        private Dictionary<string, object?> BuildClientCapabilities()
        {
            return McpClientHandshake.CapabilitiesFor(_RequestDispatcher, ClientCapabilities, _ProtocolVersion);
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

        private void RaiseConnected()
        {
            if (Connected != null && _BaseUrl != null)
            {
                ClientConnectedEventArgs eventArgs = new ClientConnectedEventArgs(_BaseUrl, ClientConnectionTypeEnum.Http);
                foreach (Delegate handler in Connected.GetInvocationList())
                {
                    try
                    {
                        ((EventHandler<ClientConnectedEventArgs>)handler)(this, eventArgs);
                    }
                    catch
                    {
                        // Swallow exceptions in event handlers to prevent cascading failures
                    }
                }
            }
        }

        private void RaiseDisconnected(string reason)
        {
            if (Disconnected != null && _BaseUrl != null)
            {
                ClientDisconnectedEventArgs eventArgs = new ClientDisconnectedEventArgs(_ConnectedUtc, _BaseUrl, ClientConnectionTypeEnum.Http, reason);
                foreach (Delegate handler in Disconnected.GetInvocationList())
                {
                    try
                    {
                        ((EventHandler<ClientDisconnectedEventArgs>)handler)(this, eventArgs);
                    }
                    catch
                    {
                        // Swallow exceptions in event handlers to prevent cascading failures
                    }
                }
            }
        }

        private void RaiseRequestSent(RequestSentEventArgs eventArgs)
        {
            if (RequestSent != null)
            {
                foreach (Delegate handler in RequestSent.GetInvocationList())
                {
                    try
                    {
                        ((EventHandler<RequestSentEventArgs>)handler)(this, eventArgs);
                    }
                    catch
                    {
                        // Swallow exceptions in event handlers to prevent cascading failures
                    }
                }
            }
        }

        private void RaiseResponseReceived(ResponseReceivedEventArgs eventArgs)
        {
            if (ResponseReceived != null)
            {
                foreach (Delegate handler in ResponseReceived.GetInvocationList())
                {
                    try
                    {
                        ((EventHandler<ResponseReceivedEventArgs>)handler)(this, eventArgs);
                    }
                    catch
                    {
                        // Swallow exceptions in event handlers to prevent cascading failures
                    }
                }
            }
        }
    }
}
