namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    /// <summary>
    /// Hosts an A2A v1.0 agent over HTTP: the public Agent Card at <see cref="A2AProtocol.AgentCardPath"/>, the
    /// extended Agent Card at <see cref="A2AProtocol.ExtendedAgentCardPath"/>, the JSON-RPC binding at the RPC
    /// path (default <c>/a2a</c>), the HTTP+JSON (REST) binding, and SSE streaming for streaming methods.
    /// Requests are gated in order by <see cref="RestrictToLoopbackClients"/>, <see cref="OriginPolicy"/>, CORS
    /// preflight handling, and <see cref="AuthenticationHandler"/>. When the Agent Card advertises push notifications,
    /// every task event is delivered to the task's registered webhooks (see <see cref="PushNotificationUrlValidator"/>,
    /// <see cref="PushNotificationTimeoutMs"/>, and <see cref="PushNotificationMaxAttempts"/>). JSON-RPC errors are
    /// returned with HTTP 200 and a JSON-RPC error body; HTTP+JSON errors use the A2A status mapping. Requests are handled concurrently; configure
    /// properties before calling <see cref="StartAsync"/>. The operation methods (for example
    /// <see cref="SendMessageAsync"/>) are the same ones the HTTP bindings call and can also be invoked in-process.
    /// </summary>
    public sealed partial class A2AHttpServer : IDisposable
    {
        private readonly string _Hostname;
        private readonly int _Port;
        private readonly A2AEndpoint _Endpoint;
        private HttpListener? _Listener;
        private CancellationTokenSource? _TokenSource;
        private Task? _ListenTask;
        private bool _IsDisposed;
        private OriginPolicy _OriginPolicy = new OriginPolicy();
        private readonly object _LifecycleLock = new object();

        /// <summary>
        /// Gets the endpoint that serves the requests. The operation methods and most settings of this class are the ones of
        /// this endpoint.
        /// </summary>
        public A2AEndpoint Endpoint => _Endpoint;

        /// <summary>
        /// Gets or sets the public Agent Card, served without authentication at
        /// <see cref="A2AProtocol.AgentCardPath"/>. Its <c>capabilities</c> also gate server behavior:
        /// push notification methods require <c>pushNotifications</c>, and the extended card requires
        /// <c>extendedAgentCard</c>. Set in the constructor.
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when set to null.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the server was created from an endpoint with more than one agent. Use the agents themselves then.</exception>
        public AgentCard AgentCard
        {
            get => Agent.Card;
            set => Agent.Card = value;
        }

        /// <summary>
        /// Gets or sets the extended Agent Card, returned by <c>GetExtendedAgentCard</c> and
        /// <see cref="A2AProtocol.ExtendedAgentCardPath"/> to authenticated callers when
        /// <see cref="AgentCard"/> advertises <c>capabilities.extendedAgentCard</c>. Default is null, which returns
        /// <see cref="A2AErrorCode.ExtendedAgentCardNotConfigured"/> when the capability is advertised.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the server was created from an endpoint with more than one agent. Use the agents themselves then.</exception>
        public AgentCard? ExtendedAgentCard
        {
            get => Agent.ExtendedCard;
            set => Agent.ExtendedCard = value;
        }

        /// <summary>
        /// Gets the agent handler that processes messages. Null until one is passed to the constructor or
        /// <see cref="RegisterHandler"/>; message and cancel requests fail with
        /// <see cref="A2AErrorCode.InternalError"/> while it is null.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the server was created from an endpoint with more than one agent. Use the agents themselves then.</exception>
        public IA2AAgentHandler? Handler => Agent.Handler;

        /// <summary>
        /// Gets or sets an optional asynchronous authentication handler. When set, every request that passes the
        /// loopback and origin checks, except CORS preflight (<c>OPTIONS</c>) and <c>GET</c> of the public Agent
        /// Card, is passed to it. On failure the server returns the result's
        /// <see cref="AuthenticationResult.StatusCode"/>, <see cref="AuthenticationResult.Headers"/> (for example
        /// <c>WWW-Authenticate</c>), and <see cref="AuthenticationResult.ErrorMessage"/> (default text
        /// <c>Unauthorized</c>). On success the result's <see cref="AuthenticationResult.Principal"/> and
        /// <see cref="AuthenticationResult.Claims"/> are copied onto <see cref="A2ARequestContext"/>. Default is
        /// null, which performs no authentication; the loopback and origin checks still apply.
        /// </summary>
        public Func<HttpListenerRequest, Task<AuthenticationResult>>? AuthenticationHandler { get; set; }

        /// <summary>
        /// Gets or sets whether CORS headers are sent. When enabled, a request from a browser origin that
        /// <see cref="OriginPolicy"/> allows receives <c>Access-Control-Allow-Origin</c> set to that origin (never
        /// <c>*</c>), <c>Vary: Origin</c>, and the <see cref="CorsHeaders"/>. Requests without an <c>Origin</c>
        /// header receive no CORS headers. Origins the policy rejects get HTTP 403 whether CORS is on or off.
        /// Default is true.
        /// </summary>
        public bool EnableCors { get; set; } = true;

        /// <summary>
        /// Gets or sets additional CORS headers sent to allowed browser origins when <see cref="EnableCors"/> is
        /// true. An <c>Access-Control-Allow-Origin</c> or <c>Vary</c> entry is ignored, because the allowed origin
        /// is always echoed; use <see cref="OriginPolicy"/> to choose origins.
        /// </summary>
        public Dictionary<string, string> CorsHeaders { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Access-Control-Allow-Methods", "GET, POST, DELETE, OPTIONS" },
            { "Access-Control-Allow-Headers", HttpAccessGuard.DefaultAllowHeaders },
            { "Access-Control-Expose-Headers", "WWW-Authenticate" },
            { "Access-Control-Max-Age", "86400" }
        };

        /// <summary>
        /// Gets or sets the policy that decides which browser origins may call the server. A request whose
        /// <c>Origin</c> the policy rejects receives HTTP 403 with no CORS headers, before preflight handling and
        /// authentication, including requests for the public Agent Card. The default allows requests without an
        /// <c>Origin</c> header and loopback origins. Setting null restores the default policy.
        /// </summary>
        public OriginPolicy OriginPolicy
        {
            get => _OriginPolicy;
            set => _OriginPolicy = value ?? new OriginPolicy();
        }

        /// <summary>
        /// Gets or sets whether only loopback clients are served. When true, a request whose remote address is
        /// not loopback receives HTTP 403. Default is true when the server is constructed with a loopback host
        /// name (<c>localhost</c>, <c>127.x.x.x</c>, or <c>::1</c>) and false otherwise. On Windows a
        /// <c>localhost</c> prefix is served on every interface and routed by the spoofable <c>Host</c> header,
        /// so this check is what keeps such a server local.
        /// </summary>
        public bool RestrictToLoopbackClients { get; set; }

        /// <summary>
        /// Gets or sets an optional validator for push notification webhook URLs, which replaces
        /// <see cref="PushNotificationAddressPolicy"/>. When null (the default), the policy decides, both when the
        /// configuration is created and when the server connects. When set, the delegate alone decides: return true to allow
        /// the URL; connect-time address checks are then skipped. A URL that fails validation is rejected with
        /// <see cref="A2AErrorCode.InvalidParams"/> when the configuration is created. Redirects are never followed and no
        /// proxy is used.
        /// </summary>
        public Func<Uri, bool>? PushNotificationUrlValidator
        {
            get => _Endpoint.PushNotificationUrlValidator;
            set => _Endpoint.PushNotificationUrlValidator = value;
        }

        /// <summary>
        /// Gets or sets the timeout for each push notification request, in milliseconds. Default is 10000 (the A2A
        /// specification recommends 10 to 30 seconds). Minimum 1000, maximum 300000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is outside 1000 to 300000.</exception>
        public int PushNotificationTimeoutMs
        {
            get => _Endpoint.PushNotificationTimeoutMs;
            set => _Endpoint.PushNotificationTimeoutMs = value;
        }

        /// <summary>
        /// Gets or sets how many times a push notification is attempted before it is dropped. Failed attempts (a
        /// non-2xx response, a timeout, or a connection error) are retried with exponential backoff starting at 500
        /// milliseconds. Default is 3. Minimum 1, maximum 10.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is outside 1 to 10.</exception>
        public int PushNotificationMaxAttempts
        {
            get => _Endpoint.PushNotificationMaxAttempts;
            set => _Endpoint.PushNotificationMaxAttempts = value;
        }

        /// <summary>
        /// Gets or sets whether a request must say which A2A protocol version it uses, in the
        /// <see cref="A2AProtocol.VersionHeader"/> header or a query parameter of the same name. When false (the default), a
        /// request without one is served as <c>1.0</c>. When true, it is refused with
        /// <see cref="A2AErrorCode.VersionNotSupported"/>, which is what the specification asks for (a missing version
        /// means 0.3). A version that is present but not in <see cref="A2AProtocol.SupportedVersions"/> is refused either
        /// way. The public Agent Card never needs a version.
        /// </summary>
        public bool RequireVersionHeader
        {
            get => _Endpoint.RequireVersionHeader;
            set => _Endpoint.RequireVersionHeader = value;
        }

        /// <summary>
        /// Gets or sets the maximum size in bytes of one request body. A larger body gets HTTP 413 with the binding's usual
        /// error body; a body that declares a larger <c>Content-Length</c> is refused before it is read. Files sent inline
        /// count after base64 encoding. Default is 16 MiB (16777216 bytes). Minimum is 4096 bytes.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 4096.</exception>
        public int MaxRequestBodySize
        {
            get => _Endpoint.MaxRequestBodySize;
            set => _Endpoint.MaxRequestBodySize = value;
        }

        /// <summary>
        /// Gets or sets how long a client may reuse the public Agent Card before it asks again, sent as
        /// <c>Cache-Control: public, max-age</c>. The card always has an <c>ETag</c>, so asking again costs little when
        /// nothing changed (HTTP 304). Lower this before changing <see cref="AgentCard"/> at run time;
        /// <see cref="TimeSpan.Zero"/> sends <c>no-cache</c>, which makes clients ask every time. The extended card is never
        /// cached. Default is 5 minutes. Minimum is zero, maximum is 365 days.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is negative or over 365 days.</exception>
        public TimeSpan AgentCardMaxAge
        {
            get => _Endpoint.AgentCardMaxAge;
            set => _Endpoint.AgentCardMaxAge = value;
        }

        /// <summary>
        /// Gets or sets which addresses push notifications may be sent to. The default policy allows public addresses only. See
        /// <see cref="A2AEndpoint.PushNotificationAddressPolicy"/>. Setting null restores the default policy.
        /// </summary>
        public OutboundAddressPolicy PushNotificationAddressPolicy
        {
            get => _Endpoint.PushNotificationAddressPolicy;
            set => _Endpoint.PushNotificationAddressPolicy = value;
        }

        /// <summary>
        /// Gets or sets a hook that runs before each attempt to send a push notification, for example to sign it. See
        /// <see cref="A2AEndpoint.PushNotificationRequestHook"/>. Default is null.
        /// </summary>
        public Func<A2APushNotificationRequest, CancellationToken, Task>? PushNotificationRequestHook
        {
            get => _Endpoint.PushNotificationRequestHook;
            set => _Endpoint.PushNotificationRequestHook = value;
        }

        /// <summary>
        /// Gets or sets the store for push notification configurations. Default is a new
        /// <see cref="InMemoryA2APushConfigStore"/>. Setting null restores that. Configure before <see cref="StartAsync"/>.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the server was created from an endpoint with more than one agent. Use the agents themselves then.</exception>
        public IA2APushConfigStore PushConfigStore
        {
            get => Agent.PushConfigStore;
            set => Agent.PushConfigStore = value;
        }

        /// <summary>
        /// Gets or sets whether a message with an ID the same caller already sent is recognized as a repeat. See
        /// <see cref="A2AEndpoint.DeduplicateMessages"/>. Default is false.
        /// </summary>
        public bool DeduplicateMessages
        {
            get => _Endpoint.DeduplicateMessages;
            set => _Endpoint.DeduplicateMessages = value;
        }

        /// <summary>
        /// Occurs after each attempt to deliver a push notification. See
        /// <see cref="A2AEndpoint.PushNotificationAttempted"/>. The sender is <see cref="Endpoint"/>.
        /// </summary>
        public event EventHandler<A2APushNotificationAttemptedEventArgs>? PushNotificationAttempted
        {
            add => _Endpoint.PushNotificationAttempted += value;
            remove => _Endpoint.PushNotificationAttempted -= value;
        }

        /// <summary>
        /// Occurs when the server logs a diagnostic message, such as a rejected request or a background handler error.
        /// </summary>
        public event EventHandler<string>? Log;

        /// <summary>
        /// Initializes a new instance of the <see cref="A2AHttpServer"/> class. The server does not listen until
        /// <see cref="StartAsync"/> is called.
        /// </summary>
        /// <param name="hostname">The host name to listen on. Use <c>*</c> or <c>+</c> for all interfaces (requires admin rights or a URL ACL on Windows). A loopback name (<c>localhost</c>, <c>127.0.0.1</c>, <c>::1</c>) serves loopback clients only; see <see cref="RestrictToLoopbackClients"/>.</param>
        /// <param name="port">The port to listen on, from 0 to 65535.</param>
        /// <param name="agentCard">The public Agent Card. Must not be null.</param>
        /// <param name="handler">The agent handler. Default is null; register one later with <see cref="RegisterHandler"/>.</param>
        /// <param name="taskStore">The task store. Default is null, which uses a new <see cref="InMemoryA2ATaskStore"/>.</param>
        /// <param name="rpcPath">The JSON-RPC endpoint path. Default is <c>/a2a</c>.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="hostname"/> is null, empty, or whitespace, or <paramref name="agentCard"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="port"/> is outside 0 to 65535.</exception>
        public A2AHttpServer(string hostname, int port, AgentCard agentCard, IA2AAgentHandler? handler = null, IA2ATaskStore? taskStore = null, string rpcPath = "/a2a")
            : this(new A2AEndpoint(new A2AAgent(String.Empty, agentCard, handler, taskStore)) { RpcPath = rpcPath, IsHosted = true }, hostname, port)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="A2AHttpServer"/> class that serves an endpoint, for example one with
        /// several agents, or one that an <see cref="A2AGrpcServer"/> serves too. The server does not dispose the endpoint, and
        /// tasks keep running when the server stops.
        /// </summary>
        /// <param name="endpoint">The endpoint. Must not be null.</param>
        /// <param name="hostname">The host name to listen on, as in the other constructor.</param>
        /// <param name="port">The port to listen on, from 0 to 65535.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="endpoint"/> is null, or <paramref name="hostname"/> is null, empty, or whitespace.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="port"/> is outside 0 to 65535.</exception>
        public A2AHttpServer(A2AEndpoint endpoint, string hostname, int port)
        {
            if (endpoint == null) throw new ArgumentNullException(nameof(endpoint));
            if (String.IsNullOrWhiteSpace(hostname)) throw new ArgumentNullException(nameof(hostname));
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));

            _Hostname = hostname;
            _Port = port;
            RestrictToLoopbackClients = LoopbackAddresses.IsLoopbackHostname(hostname);
            _Endpoint = endpoint;
            _Endpoint.Log += OnEndpointLog;
        }

        /// <summary>
        /// Sets or replaces the agent handler. Requests already in progress keep the handler they started with.
        /// </summary>
        /// <param name="handler">The agent handler.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="handler"/> is null.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the server was created from an endpoint with more than one agent. Use the agents themselves then.</exception>
        public void RegisterHandler(IA2AAgentHandler handler)
        {
            Agent.Handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        /// <summary>
        /// Starts listening and returns once the listener is running; requests are then accepted on a background
        /// loop until <see cref="Stop"/> or <see cref="Dispose"/> is called or <paramref name="token"/> is canceled.
        /// After <see cref="Stop"/> the server can be started again.
        /// </summary>
        /// <param name="token">Cancellation token that stops the server when canceled.</param>
        /// <returns>A task that completes when the listener has started.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the server is already running.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the server has been disposed.</exception>
        /// <exception cref="HttpListenerException">Thrown when the listener cannot bind the prefix (for example the port is in use, or a non-loopback prefix lacks permission).</exception>
        public async Task StartAsync(CancellationToken token = default)
        {
            lock (_LifecycleLock)
            {
                if (_IsDisposed) throw new ObjectDisposedException(nameof(A2AHttpServer));
                if (_Listener != null)
                {
                    throw new InvalidOperationException("Server is already started.");
                }

                HttpListener listener = new HttpListener();
                string prefixHost = _Hostname == "*" ? "+" : _Hostname;
                listener.Prefixes.Add($"http://{prefixHost}:{_Port}/");
                listener.Start();

                _TokenSource = CancellationTokenSource.CreateLinkedTokenSource(token);
                _Listener = listener;
                if (_Endpoint.IsHosted) _Endpoint.HostToken = _TokenSource.Token;
                CancellationToken loopToken = _TokenSource.Token;
                _ListenTask = Task.Run(() => ListenLoopAsync(listener, loopToken));
            }

            await Task.Yield();
        }

        /// <summary>
        /// Stops accepting requests, cancels in-flight request processing, and waits up to five seconds for the
        /// accept loop to finish. The server can then be started again with <see cref="StartAsync"/>. Safe to call
        /// more than once. Pending push notifications continue until <see cref="Dispose"/>.
        /// </summary>
        public void Stop()
        {
            HttpListener? listener;
            CancellationTokenSource? tokenSource;
            Task? listenTask;
            lock (_LifecycleLock)
            {
                listener = _Listener;
                tokenSource = _TokenSource;
                listenTask = _ListenTask;
                _Listener = null;
                _TokenSource = null;
                _ListenTask = null;
                if (_Endpoint.IsHosted) _Endpoint.HostToken = null;
            }

            try
            {
                tokenSource?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                listener?.Stop();
                listener?.Close();
            }
            catch
            {
            }

            try
            {
                listenTask?.Wait(TimeSpan.FromSeconds(5));
            }
            catch
            {
            }

            tokenSource?.Dispose();
        }

        /// <summary>
        /// Stops the server and releases the listener, and the endpoint unless it was passed to the constructor. Safe to call
        /// more than once.
        /// </summary>
        public void Dispose()
        {
            if (_IsDisposed)
            {
                return;
            }

            Stop();
            _IsDisposed = true;
            _Endpoint.Log -= OnEndpointLog;
            if (_Endpoint.IsHosted) _Endpoint.Dispose();
        }

        private async Task ListenLoopAsync(HttpListener listener, CancellationToken token)
        {
            while (!token.IsCancellationRequested && listener.IsListening)
            {
                try
                {
                    HttpListenerContext context = await listener.GetContextAsync().ConfigureAwait(false);
                    _ = Task.Run(() => HandleRequestAsync(context, token));
                }
                catch (Exception ex) when (token.IsCancellationRequested || ex is HttpListenerException || ex is ObjectDisposedException)
                {
                    break;
                }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext context, CancellationToken token)
        {
            string path = context.Request.Url?.AbsolutePath ?? "/";
            VoltaicOperation? operation = HttpListenerTelemetry.StartRequest(context.Request, VoltaicTelemetryNames.ProtocolA2A, _Endpoint.RouteOf(context.Request.HttpMethod, path));
            try
            {
                await HandleRequestCoreAsync(context, token).ConfigureAwait(false);
            }
            finally
            {
                HttpListenerTelemetry.Finish(operation, context.Response);
            }
        }

        private async Task HandleRequestCoreAsync(HttpListenerContext context, CancellationToken token)
        {
            string path = context.Request.Url?.AbsolutePath ?? "/";
            try
            {
                if (!HttpAccessGuard.IsRemoteAllowed(context.Request, RestrictToLoopbackClients))
                {
                    VoltaicInstruments.AccessDenied(VoltaicTelemetryNames.ProtocolA2A, VoltaicTelemetryNames.TransportHttp, "loopback_only");
                    Log?.Invoke(this, $"Rejected remote client {context.Request.RemoteEndPoint}: the server accepts loopback clients only");
                    await HttpAccessGuard.RejectAsync(context, 403, "Remote connections are not allowed.", token).ConfigureAwait(false);
                    return;
                }

                string? origin = HttpAccessGuard.GetOrigin(context.Request);
                if (!_OriginPolicy.IsAllowed(origin))
                {
                    VoltaicInstruments.AccessDenied(VoltaicTelemetryNames.ProtocolA2A, VoltaicTelemetryNames.TransportHttp, "origin");
                    Log?.Invoke(this, $"Rejected request from disallowed origin '{origin}'");
                    await HttpAccessGuard.RejectAsync(context, 403, "Origin not allowed.", token).ConfigureAwait(false);
                    return;
                }

                HttpAccessGuard.ApplyCorsHeaders(context, EnableCors, CorsHeaders);
                if (context.Request.HttpMethod == "OPTIONS")
                {
                    context.Response.StatusCode = 204;
                    context.Response.Close();
                    return;
                }

                AuthenticationResult? caller = null;
                if (AuthenticationHandler != null && !_Endpoint.IsPublicCardRequest(context.Request.HttpMethod, path))
                {
                    AuthenticationResult auth = await AuthenticationHandler(context.Request).ConfigureAwait(false);
                    if (!auth.IsAuthenticated)
                    {
                        VoltaicInstruments.AccessDenied(VoltaicTelemetryNames.ProtocolA2A, VoltaicTelemetryNames.TransportHttp, auth.StatusCode == 403 ? "insufficient_scope" : "authentication");
                        foreach (KeyValuePair<string, string> header in auth.Headers)
                        {
                            if (String.IsNullOrEmpty(header.Key) || header.Value == null) continue;
                            context.Response.AddHeader(header.Key, header.Value);
                        }

                        await SendTextAsync(context, auth.StatusCode, auth.ErrorMessage ?? "Unauthorized", token).ConfigureAwait(false);
                        return;
                    }

                    caller = auth;
                }

                A2AEndpointRequest request = CreateRequest(context.Request, path, caller);
                await using A2AEndpointResponse response = await _Endpoint.HandleAsync(request, token).ConfigureAwait(false);
                await SendAsync(context, response, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Once a stream has started there is no way to report an error but to break the connection off.
                if (context.Response.SendChunked || token.IsCancellationRequested)
                {
                    LogMessage($"A2A response error: {ex.Message}");
                    context.Response.Abort();
                    return;
                }

                await using A2AEndpointResponse response = _Endpoint.RestError(ex);
                await SendAsync(context, response, token).ConfigureAwait(false);
            }
        }

        private static A2AEndpointRequest CreateRequest(HttpListenerRequest source, string path, AuthenticationResult? caller)
        {
            A2AEndpointRequest request = new A2AEndpointRequest
            {
                Method = source.HttpMethod,
                Path = path,
                Query = source.Url?.Query ?? String.Empty,
                Body = source.InputStream,
                Caller = caller
            };
            foreach (string? name in source.Headers.AllKeys)
            {
                if (name != null) request.Headers[name] = source.Headers[name] ?? String.Empty;
            }

            return request;
        }

        private async Task SendAsync(HttpListenerContext context, A2AEndpointResponse response, CancellationToken token)
        {
            context.Response.StatusCode = response.StatusCode;
            foreach (KeyValuePair<string, string> header in response.Headers)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(header.Key, "Content-Type")) context.Response.ContentType = header.Value;
                else context.Response.AddHeader(header.Key, header.Value);
            }

            // With CORS on, the headers depend on the Origin, so a cache may not reuse a card that had none for a browser that
            // sends one. ApplyCorsHeaders says so only when there is an Origin.
            if (EnableCors && response.Headers.ContainsKey("ETag") && String.IsNullOrEmpty(context.Response.Headers["Vary"])) context.Response.AddHeader("Vary", "Origin");

            if (response.Events != null) context.Response.SendChunked = true;
            else if (response.Body.Length > 0) context.Response.ContentLength64 = response.Body.Length;
            await response.WriteToAsync(context.Response.OutputStream, token).ConfigureAwait(false);
            context.Response.Close();
        }

        private static async Task SendTextAsync(HttpListenerContext context, int statusCode, string text, CancellationToken token)
        {
            byte[] buffer = Encoding.UTF8.GetBytes(text);
            context.Response.StatusCode = statusCode;
            context.Response.ContentType = "text/plain";
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            context.Response.Close();
        }

        private A2AAgent Agent => _Endpoint.SingleAgent ?? throw new InvalidOperationException("The server's endpoint resolves its agents, so there is no single agent to configure here.");

        private void OnEndpointLog(object? sender, string message)
        {
            Log?.Invoke(this, message);
        }

        private void LogMessage(string message)
        {
            Log?.Invoke(this, $"[{DateTime.UtcNow:HH:mm:ss.fffZ}] {message}");
        }
    }
}
