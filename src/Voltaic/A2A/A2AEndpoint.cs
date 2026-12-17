namespace Voltaic.A2A
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    /// <summary>
    /// Serves one or more A2A v1.0 agents without doing any networking, so that they can live in any web server: ASP.NET Core,
    /// Watson, a serverless function, or a test with no socket. Pass each HTTP request to <see cref="HandleAsync"/> and write
    /// the answer. It serves the Agent Cards, the JSON-RPC binding, the HTTP+JSON binding, and their event streams.
    /// <see cref="A2AHttpServer"/> and <see cref="A2AGrpcServer"/> are hosts built on this class, and can share an instance.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The host is responsible for TLS, authentication, CORS, and browser origin checks, and must do them before it calls the
    /// endpoint. Serve the public Agent Card without authentication (see <see cref="IsPublicCardRequest"/>).
    /// </para>
    /// <para>
    /// The operation methods (for example <see cref="GetTaskAsync"/>) are the ones the bindings call and can be used in-process.
    /// Without an <see cref="A2ACallContext"/> they act for the hosting application and can see every caller's tasks, except
    /// when an agent handler calls them: then they act for the caller the handler is working for.
    /// </para>
    /// <para>
    /// Subscribers must be connected to the process that runs their task: events are not shared between processes. Configure
    /// the properties before the first request. Requests are handled concurrently. <see cref="Dispose"/> cancels running
    /// handlers and push deliveries.
    /// </para>
    /// </remarks>
    public sealed partial class A2AEndpoint : IDisposable
    {
        private readonly IA2AAgentResolver _Resolver;
        private readonly A2ATaskEventNotifier _Notifier = new A2ATaskEventNotifier();
        private readonly A2ATaskGates _Gates = new A2ATaskGates();
        private readonly ConcurrentDictionary<string, A2AMessageClaim> _ActiveMessages = new ConcurrentDictionary<string, A2AMessageClaim>(StringComparer.Ordinal);
        private readonly object _PushLock = new object();
        private readonly Dictionary<string, Task> _PushTails = new Dictionary<string, Task>(StringComparer.Ordinal);
        private readonly CancellationTokenSource _Shutdown = new CancellationTokenSource();
        private readonly HttpClient _PushClient;
        private readonly CancellationToken _ShutdownToken;
        private OutboundAddressPolicy _PushNotificationAddressPolicy = new OutboundAddressPolicy();
        private int _PushNotificationTimeoutMs = 10000;
        private int _PushNotificationMaxAttempts = 3;
        private int _MaxRequestBodySize = 16 * 1024 * 1024;
        private TimeSpan _AgentCardMaxAge = A2ACardCaching.DefaultMaxAge;
        private string _RpcPath = "/a2a";
        private string? _AgentsPath;
        private int _IsDisposed;

        /// <summary>
        /// Initializes a new instance of the <see cref="A2AEndpoint"/> class that serves one agent.
        /// </summary>
        /// <param name="agent">The agent. Must not be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="agent"/> is null.</exception>
        public A2AEndpoint(A2AAgent agent)
            : this(new A2ASingleAgentResolver(agent))
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="A2AEndpoint"/> class that serves the agents a resolver finds, for
        /// example an <see cref="A2AAgentRegistry"/>.
        /// </summary>
        /// <param name="resolver">The resolver. Must not be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="resolver"/> is null.</exception>
        public A2AEndpoint(IA2AAgentResolver resolver)
        {
            VoltaicInstruments.EnsureCreated();
            _Resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
            _ShutdownToken = _Shutdown.Token;
            _PushClient = new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectCallback = (context, token) => _PushNotificationAddressPolicy.ConnectAsync(context, PushNotificationUrlValidator == null, token)
            })
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }

        /// <summary>
        /// Gets or sets the path of the JSON-RPC binding, below the path the endpoint is mounted at. Default is <c>/a2a</c>.
        /// </summary>
        public string RpcPath
        {
            get => _RpcPath;
            set => _RpcPath = NormalizePath(value);
        }

        /// <summary>
        /// Gets or sets a path below which every agent has its own base path. With <c>/agents</c>, the request
        /// <c>/agents/billing/a2a</c> is the JSON-RPC binding of the agent with the ID <c>billing</c>, and
        /// <c>/agents/billing/.well-known/agent-card.json</c> is its card. Default is null: paths name no agent, and the
        /// resolver gets the ID the host put in <see cref="A2AEndpointRequest.AgentId"/>.
        /// </summary>
        public string? AgentsPath
        {
            get => _AgentsPath;
            set => _AgentsPath = String.IsNullOrWhiteSpace(value) || value.Trim('/').Length == 0 ? null : "/" + value.Trim('/');
        }

        /// <summary>
        /// Gets or sets whether a request must say which A2A protocol version it uses. When false (the default), a request
        /// without one is served as <c>1.0</c>. When true, it is refused with <see cref="A2AErrorCode.VersionNotSupported"/>,
        /// which is what the specification asks for. A version that is not in <see cref="A2AProtocol.SupportedVersions"/> is
        /// refused either way. The public Agent Card never needs one.
        /// </summary>
        public bool RequireVersionHeader { get; set; }

        /// <summary>
        /// Gets or sets whether a message with an ID the same caller already sent is recognized as a repeat. Default is false:
        /// every message runs the agent. The task store must support it (<see cref="IA2ATaskStore.ClaimMessageAsync"/>);
        /// <see cref="InMemoryA2ATaskStore"/> does. Messages without an ID are never repeats.
        /// </summary>
        /// <remarks>
        /// A repeated <c>SendMessage</c> returns the task of the first one as it is now, and a repeated
        /// <c>SendStreamingMessage</c> returns that task and then its remaining events. A repeat that arrives before the first
        /// message has saved its task waits for it. When the first message failed before it saved anything, the repeat runs.
        /// When the agent answered the first message without creating a task, there is nothing to return, and the repeat fails
        /// with <see cref="A2AErrorCode.InvalidParams"/>.
        /// </remarks>
        public bool DeduplicateMessages { get; set; }

        /// <summary>
        /// Gets or sets the maximum size in bytes of one request body. A larger body gets HTTP 413. Files sent inline count
        /// after base64 encoding. Default is 16 MiB (16777216 bytes). Minimum is 4096 bytes.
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
        /// Gets or sets how long a client may reuse a public Agent Card before it asks again, sent as
        /// <c>Cache-Control: public, max-age</c>. <see cref="TimeSpan.Zero"/> sends <c>no-cache</c>. Default is 5 minutes.
        /// Minimum is zero, maximum is 365 days.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is negative or over 365 days.</exception>
        public TimeSpan AgentCardMaxAge
        {
            get => _AgentCardMaxAge;
            set => _AgentCardMaxAge = A2ACardCaching.Validate(value);
        }

        /// <summary>
        /// Gets or sets which addresses push notifications may be sent to. The default policy allows public addresses only.
        /// Not used while <see cref="PushNotificationUrlValidator"/> is set. Setting null restores the default policy.
        /// </summary>
        public OutboundAddressPolicy PushNotificationAddressPolicy
        {
            get => _PushNotificationAddressPolicy;
            set => _PushNotificationAddressPolicy = value ?? new OutboundAddressPolicy();
        }

        /// <summary>
        /// Gets or sets a validator that replaces <see cref="PushNotificationAddressPolicy"/>: when set, it alone decides
        /// whether a webhook URL is accepted, and connections are not checked again. Default is null.
        /// </summary>
        public Func<Uri, bool>? PushNotificationUrlValidator { get; set; }

        /// <summary>
        /// Gets or sets a hook that runs before each attempt to send a push notification, after Voltaic has set its own
        /// headers, for example to sign the request. It may add headers. An exception fails that attempt only, and the next one
        /// calls the hook again. The token is canceled after <see cref="PushNotificationTimeoutMs"/>. Default is null.
        /// </summary>
        public Func<A2APushNotificationRequest, CancellationToken, Task>? PushNotificationRequestHook { get; set; }

        /// <summary>
        /// Gets or sets the timeout for each push notification request, in milliseconds. Default is 10000. Minimum 1000,
        /// maximum 300000.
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
        /// Gets or sets how many times a push notification is attempted before it is dropped, with exponential backoff starting
        /// at 500 milliseconds. Default is 3. Minimum 1, maximum 10.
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
        /// Occurs after each attempt to deliver a push notification. Handlers run on the delivery's own task, so a slow one
        /// delays later notifications to the same webhook. Exceptions they throw are ignored.
        /// </summary>
        public event EventHandler<A2APushNotificationAttemptedEventArgs>? PushNotificationAttempted;

        /// <summary>
        /// Occurs when the endpoint logs a diagnostic message, such as a request error or an ignored event.
        /// </summary>
        public event EventHandler<string>? Log;

        // The agent of an endpoint that serves exactly one.
        internal A2AAgent? SingleAgent => (_Resolver as A2ASingleAgentResolver)?.Agent;

        // True when a server created this endpoint for itself. Agent work then runs on the server's lifetime, and on the
        // caller's token while the server is not running.
        internal bool IsHosted { get; set; }

        internal CancellationToken? HostToken { get; set; }

        private CancellationToken? Lifetime => IsHosted ? HostToken : _ShutdownToken;

        /// <summary>
        /// Returns whether a request is for a public Agent Card, which clients fetch before they can authenticate. Every other
        /// request should be authenticated when the host requires it.
        /// </summary>
        /// <param name="method">The HTTP method, in upper case.</param>
        /// <param name="path">The request path below the path the endpoint is mounted at.</param>
        /// <returns>True for a <c>GET</c> of a public Agent Card.</returns>
        public bool IsPublicCardRequest(string method, string path)
        {
            return method == "GET" && IsCardPath(SplitAgentPath(path ?? "/", out string? _));
        }

        /// <summary>
        /// Cancels running handlers and pending push deliveries, and releases the endpoint. Requests that arrive later fail.
        /// Safe to call more than once.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _IsDisposed, 1) != 0) return;
            _Shutdown.Cancel();
            _PushClient.Dispose();
            _Shutdown.Dispose();
        }

        internal static VoltaicOperation? StartBindingOperation(string transport, string? method)
        {
            // rpc.method is a known A2A method or _OTHER.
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

        internal static string NormalizePath(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return "/";
            return path.StartsWith("/", StringComparison.Ordinal) ? path : "/" + path;
        }

        // Finds the agent of a call, once per request. A missing context means the host itself, or the caller an agent handler
        // is working for.
        private async Task<A2AAgentCall> ResolveAgentAsync(A2ACallContext? context, string? requestTenant, CancellationToken token)
        {
            if (Volatile.Read(ref _IsDisposed) != 0) throw new ObjectDisposedException(nameof(A2AEndpoint));
            A2ACallContext call = context ?? A2ACallerContext.CurrentFor(this) ?? A2ACallContext.Host;
            call = call.With(call.AgentId, AgreeOnTenant(call.Tenant, requestTenant));
            A2AAgent agent = await _Resolver.ResolveAsync(call, token).ConfigureAwait(false) ?? throw new A2AAgentNotFoundException();
            return new A2AAgentCall(agent, call);
        }

        private void LogMessage(string message)
        {
            Log?.Invoke(this, $"[{DateTime.UtcNow:HH:mm:ss.fffZ}] {message}");
        }
    }
}
