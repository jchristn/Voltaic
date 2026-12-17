namespace Voltaic.A2A
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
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
        private static readonly byte[] _SsePrelude = Encoding.UTF8.GetBytes(": connected\n\n");
        private readonly string _Hostname;
        private readonly int _Port;
        private readonly string _RpcPath;
        private readonly IA2ATaskStore _TaskStore;
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, TaskPushNotificationConfig>> _PushConfigs = new ConcurrentDictionary<string, ConcurrentDictionary<string, TaskPushNotificationConfig>>(StringComparer.Ordinal);
        private readonly A2ATaskEventNotifier _Notifier = new A2ATaskEventNotifier();
        private readonly A2ATaskGates _Gates = new A2ATaskGates();
        private HttpListener? _Listener;
        private CancellationTokenSource? _TokenSource;
        private Task? _ListenTask;
        private bool _IsDisposed;
        private OriginPolicy _OriginPolicy = new OriginPolicy();
        private readonly object _LifecycleLock = new object();
        private readonly object _PushLock = new object();
        private readonly Dictionary<string, Task> _PushTails = new Dictionary<string, Task>(StringComparer.Ordinal);
        private readonly CancellationTokenSource _PushShutdown = new CancellationTokenSource();
        private readonly HttpClient _PushClient;
        private Func<Uri, bool>? _PushNotificationUrlValidator;
        private int _PushNotificationTimeoutMs = 10000;
        private int _PushNotificationMaxAttempts = 3;
        private int _MaxRequestBodySize = 16 * 1024 * 1024;
        private TimeSpan _AgentCardMaxAge = A2ACardCaching.DefaultMaxAge;

        /// <summary>
        /// Gets or sets the public Agent Card, served without authentication at
        /// <see cref="A2AProtocol.AgentCardPath"/>. Its <c>capabilities</c> also gate server behavior:
        /// push notification methods require <c>pushNotifications</c>, and the extended card requires
        /// <c>extendedAgentCard</c>. Set in the constructor; should not be set to null.
        /// </summary>
        public AgentCard AgentCard { get; set; }

        /// <summary>
        /// Gets or sets the extended Agent Card, returned by <c>GetExtendedAgentCard</c> and
        /// <see cref="A2AProtocol.ExtendedAgentCardPath"/> to authenticated callers when
        /// <see cref="AgentCard"/> advertises <c>capabilities.extendedAgentCard</c>. Default is null, which returns
        /// <see cref="A2AErrorCode.ExtendedAgentCardNotConfigured"/> when the capability is advertised.
        /// </summary>
        public AgentCard? ExtendedAgentCard { get; set; }

        /// <summary>
        /// Gets the agent handler that processes messages. Null until one is passed to the constructor or
        /// <see cref="RegisterHandler"/>; message and cancel requests fail with
        /// <see cref="A2AErrorCode.InternalError"/> while it is null.
        /// </summary>
        public IA2AAgentHandler? Handler { get; private set; }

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
        /// Gets or sets an optional validator for push notification webhook URLs, which replaces the built-in
        /// server-side request forgery (SSRF) protection. When null (the default), a webhook URL must be absolute
        /// <c>http</c> or <c>https</c> without user information, must not name <c>localhost</c> or a loopback,
        /// private, link-local, carrier-grade NAT, or multicast IP literal, and is re-checked when the server
        /// connects: if the host name resolves only to such addresses, delivery is refused (this also defeats DNS
        /// rebinding). Redirects are never followed and no proxy is used. When set, the delegate alone decides:
        /// return true to allow the URL (for example, an allowlist of webhook hosts, or loopback during local
        /// development); connect-time address checks are then skipped. A URL that fails validation is rejected
        /// with <see cref="A2AErrorCode.InvalidParams"/> when the configuration is created.
        /// </summary>
        public Func<Uri, bool>? PushNotificationUrlValidator
        {
            get => _PushNotificationUrlValidator;
            set => _PushNotificationUrlValidator = value;
        }

        /// <summary>
        /// Gets or sets the timeout for each push notification request, in milliseconds. Default is 10000 (the A2A
        /// specification recommends 10 to 30 seconds). Minimum 1000, maximum 300000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is outside 1000 to 300000.</exception>
        public int PushNotificationTimeoutMs
        {
            get => _PushNotificationTimeoutMs;
            set
            {
                if (value < 1000 || value > 300000) throw new ArgumentOutOfRangeException(nameof(value), "The push notification timeout must be between 1000 and 300000 milliseconds.");
                _PushNotificationTimeoutMs = value;
            }
        }

        /// <summary>
        /// Gets or sets how many times a push notification is attempted before it is dropped. Failed attempts (a
        /// non-2xx response, a timeout, or a connection error) are retried with exponential backoff starting at 500
        /// milliseconds. Default is 3. Minimum 1, maximum 10.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is outside 1 to 10.</exception>
        public int PushNotificationMaxAttempts
        {
            get => _PushNotificationMaxAttempts;
            set
            {
                if (value < 1 || value > 10) throw new ArgumentOutOfRangeException(nameof(value), "The push notification attempt count must be between 1 and 10.");
                _PushNotificationMaxAttempts = value;
            }
        }

        /// <summary>
        /// Gets or sets whether a request must say which A2A protocol version it uses, in the
        /// <see cref="A2AProtocol.VersionHeader"/> header or a query parameter of the same name. When false (the default), a
        /// request without one is served as <c>1.0</c>. When true, it is refused with
        /// <see cref="A2AErrorCode.VersionNotSupported"/>, which is what the specification asks for (a missing version
        /// means 0.3). A version that is present but not in <see cref="A2AProtocol.SupportedVersions"/> is refused either
        /// way. The public Agent Card never needs a version.
        /// </summary>
        public bool RequireVersionHeader { get; set; }

        /// <summary>
        /// Gets or sets the maximum size in bytes of one request body. A larger body gets HTTP 413 with the binding's usual
        /// error body; a body that declares a larger <c>Content-Length</c> is refused before it is read. Files sent inline
        /// count after base64 encoding. Default is 16 MiB (16777216 bytes). Minimum is 4096 bytes.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 4096.</exception>
        public int MaxRequestBodySize
        {
            get => _MaxRequestBodySize;
            set
            {
                if (value < 4096) throw new ArgumentOutOfRangeException(nameof(value), "The maximum request body size must be at least 4096 bytes.");
                _MaxRequestBodySize = value;
            }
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
            get => _AgentCardMaxAge;
            set => _AgentCardMaxAge = A2ACardCaching.Validate(value);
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
        {
            VoltaicInstruments.EnsureCreated();
            if (String.IsNullOrWhiteSpace(hostname)) throw new ArgumentNullException(nameof(hostname));
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));

            _Hostname = hostname;
            _Port = port;
            RestrictToLoopbackClients = LoopbackAddresses.IsLoopbackHostname(hostname);
            _RpcPath = NormalizePath(rpcPath);
            AgentCard = agentCard ?? throw new ArgumentNullException(nameof(agentCard));
            Handler = handler;
            _TaskStore = taskStore ?? new InMemoryA2ATaskStore();
            _PushClient = new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectCallback = ConnectToWebhookAsync
            })
            {
                Timeout = System.Threading.Timeout.InfiniteTimeSpan
            };
        }

        /// <summary>
        /// Sets or replaces the agent handler. Requests already in progress keep the handler they started with.
        /// </summary>
        /// <param name="handler">The agent handler.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="handler"/> is null.</exception>
        public void RegisterHandler(IA2AAgentHandler handler)
        {
            Handler = handler ?? throw new ArgumentNullException(nameof(handler));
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
        /// Stops the server and releases the listener. Safe to call more than once.
        /// </summary>
        public void Dispose()
        {
            if (_IsDisposed)
            {
                return;
            }

            Stop();
            _IsDisposed = true;
            _PushShutdown.Cancel();
            _PushClient.Dispose();
            _PushShutdown.Dispose();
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
            VoltaicOperation? operation = HttpListenerTelemetry.StartRequest(context.Request, VoltaicTelemetryNames.ProtocolA2A, RouteOf(context.Request.HttpMethod, path, out string? _));
            try
            {
                await HandleRequestCoreAsync(context, token).ConfigureAwait(false);
            }
            finally
            {
                HttpListenerTelemetry.Finish(operation, context.Response);
            }
        }

        // The route template of a request for telemetry (never the raw path, which carries task IDs), and the A2A method
        // an HTTP+JSON route serves (null for the Agent Card, the JSON-RPC endpoint, and unmatched paths).
        private string RouteOf(string httpMethod, string path, out string? restMethod)
        {
            restMethod = null;
            if (StringComparer.OrdinalIgnoreCase.Equals(path, A2AProtocol.AgentCardPath)) return A2AProtocol.AgentCardPath;
            if (StringComparer.OrdinalIgnoreCase.Equals(path, A2AProtocol.ExtendedAgentCardPath))
            {
                restMethod = A2AProtocol.GetExtendedAgentCard;
                return A2AProtocol.ExtendedAgentCardPath;
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(path, _RpcPath)) return _RpcPath;
            return A2ATelemetry.RestRouteOf(httpMethod, path, out restMethod);
        }

        private async Task HandleRequestCoreAsync(HttpListenerContext context, CancellationToken token)
        {
            VoltaicOperation? restOperation = null;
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

                AddCors(context);
                if (context.Request.HttpMethod == "OPTIONS")
                {
                    context.Response.StatusCode = 204;
                    context.Response.Close();
                    return;
                }

                AuthenticationResult? caller = null;
                if (AuthenticationHandler != null && !IsPublicAgentCardRequest(context.Request))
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

                // Make the authenticated caller ambient so it is copied onto the A2ARequestContext built
                // for the agent handler. Push(null) is a no-op-then-restore for unauthenticated paths.
                using (A2ACallerContext.Push(caller))
                {
                    string path = context.Request.Url?.AbsolutePath ?? "/";

                    if (context.Request.HttpMethod == "GET" && StringComparer.OrdinalIgnoreCase.Equals(path, A2AProtocol.AgentCardPath))
                    {
                        await SendAgentCardAsync(context, token).ConfigureAwait(false);
                        return;
                    }

                    RouteOf(context.Request.HttpMethod, path, out string? restMethod);
                    if (restMethod != null)
                    {
                        restOperation = StartBindingOperation(VoltaicTelemetryNames.TransportA2AHttpJson, restMethod);
                        A2AProtocolException? refused = A2AVersionCheck.Check(RequestedVersion(context.Request), RequireVersionHeader, VoltaicTelemetryNames.TransportA2AHttpJson);
                        if (refused != null) throw refused;
                    }

                    if (context.Request.HttpMethod == "GET" && StringComparer.OrdinalIgnoreCase.Equals(path, A2AProtocol.ExtendedAgentCardPath))
                    {
                        AgentCard extended = GetExtendedAgentCard();
                        context.Response.AddHeader("Cache-Control", A2ACardCaching.PrivateCacheControl);
                        await SendJsonAsync(context, extended, token).ConfigureAwait(false);
                        return;
                    }

                    if (StringComparer.OrdinalIgnoreCase.Equals(path, _RpcPath))
                    {
                        await HandleJsonRpcAsync(context, token).ConfigureAwait(false);
                        return;
                    }

                    if (await TryHandleRestAsync(context, path, token).ConfigureAwait(false))
                    {
                        return;
                    }

                    await SendTextAsync(context, 404, "Not found", token).ConfigureAwait(false);
                }
            }
            catch (A2AStreamFailedException ex)
            {
                restOperation?.Fail(ex.Cause);
                LogMessage($"A2A stream error: {ex.Message}");
                context.Response.Abort();
            }
            catch (Exception ex)
            {
                restOperation?.Fail(ex);
                LogMessage($"A2A request error: {ex.Message}");
                if (context.Response.OutputStream.CanWrite)
                {
                    await SendJsonErrorAsync(context, ex, null, token).ConfigureAwait(false);
                }
            }
            finally
            {
                restOperation?.Dispose();
            }
        }

        // Starts the A2A server operation for one request on a binding (rpc.method is a known A2A method or _OTHER).
        internal static VoltaicOperation? StartBindingOperation(string transport, string? method)
        {
            if (!VoltaicTelemetry.Enabled) return null;
            string label = method != null && A2AProtocol.IsValidMethod(method) ? method : VoltaicTelemetryNames.OtherValue;
            TagList tags = new TagList
            {
                { VoltaicTelemetryNames.AttrProtocol, VoltaicTelemetryNames.ProtocolA2A },
                { VoltaicTelemetryNames.AttrTransport, transport },
                { VoltaicTelemetryNames.AttrRpcMethod, label }
            };

            VoltaicOperation? operation = VoltaicOperation.Start(VoltaicInstruments.RpcServerDuration, VoltaicInstruments.RpcServerActive, "a2a " + label, ActivityKind.Internal, tags);
            operation?.SetSpanTag(VoltaicTelemetryNames.AttrRpcSystem, transport == VoltaicTelemetryNames.TransportA2AGrpc ? "grpc" : "jsonrpc");
            return operation;
        }

        /// <summary>
        /// Gets or sets the lifetime of a server that hosts this one without starting it (the gRPC server); null when there
        /// is none.
        /// </summary>
        internal CancellationToken? HostToken { get; set; }

        // The token agent work runs on when it may outlive the request that started it: the running server's lifetime. Used
        // in-process, without a running server, there is none and the caller's token is all there is.
        private CancellationToken? ServerLifetime => _TokenSource?.Token ?? HostToken;

        private void LogMessage(string message)
        {
            Log?.Invoke(this, $"[{DateTime.UtcNow:HH:mm:ss.fffZ}] {message}");
        }
    }
}
