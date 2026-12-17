namespace Voltaic.Mcp
{
    using Voltaic.Core;
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Text;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Provides an HTTP-based MCP (Model Context Protocol) server implementation.
    /// Supports JSON-RPC 2.0 over HTTP POST with Server-Sent Events (SSE) for server-to-client notifications.
    /// </summary>
    public partial class McpHttpServer : IDisposable
    {
        /// <summary>
        /// Gets or sets the maximum size in bytes of one request body. A larger body gets HTTP 413 with an Invalid Request
        /// error (<c>-32600</c>, no <c>id</c>); a body that declares a larger <c>Content-Length</c> is rejected before it is
        /// read. Default is 16 MiB (16777216 bytes). Minimum is 4096 bytes.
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
        /// Gets or sets a function that names the client of a request, for the rate limits and
        /// <see cref="MaxSessionsPerClient"/>. By default a client is its authenticated principal and remote address; behind
        /// a reverse proxy every request has the proxy's address, so set this to read the client's address from a header
        /// the proxy sets (and that clients cannot forge). Null or an empty result uses the remote address. Default is null.
        /// </summary>
        public Func<HttpListenerRequest, string?>? ClientIdentifier { get; set; }

        /// <summary>
        /// Gets or sets the maximum number of sessions the server holds. An <c>initialize</c> that would open one more
        /// gets HTTP 503 with an internal error (<c>-32603</c>); existing sessions are never evicted for it. Default is
        /// 10000. Minimum is 1.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 1.</exception>
        public int MaxSessions
        {
            get => _MaxSessions;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(value), "MaxSessions must be at least 1");
                _MaxSessions = value;
            }
        }

        /// <summary>
        /// Gets or sets the maximum number of sessions one client (its authenticated principal and remote address) may
        /// hold. When a client opens one more, its least recently active session is ended, so the client keeps working
        /// but cannot accumulate sessions. Default is 100. Minimum is 1.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 1.</exception>
        public int MaxSessionsPerClient
        {
            get => _MaxSessionsPerClient;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(value), "MaxSessionsPerClient must be at least 1");
                _MaxSessionsPerClient = value;
            }
        }

        /// <summary>
        /// Gets or sets the session timeout in seconds. A session with no request, open stream, or other activity for
        /// longer than this, and no request still running, is expired (checked every half timeout, between 5 and 60
        /// seconds); a long-running request
        /// keeps its session alive. Default is 300 seconds (5 minutes). Minimum is 10 seconds.
        /// </summary>
        public int SessionTimeoutSeconds
        {
            get => _SessionTimeoutSeconds;
            set
            {
                if (value < 10) throw new ArgumentOutOfRangeException(nameof(value), "Session timeout must be at least 10 seconds");
                _SessionTimeoutSeconds = value;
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
        /// Gets or sets how long a stateless (<c>2026-07-28</c>) request may run silently before its response turns into
        /// an SSE stream that carries a keep-alive comment every interval, so a client that closed the stream (which that
        /// revision defines as cancellation) is noticed, and the request cancelled, while the handler runs:
        /// <see cref="HttpListener"/> detects a closed connection only by writing to it. A response that completes within
        /// the interval keeps its exact HTTP status (for example 400 for <c>-32021</c>); once the first keep-alive is sent
        /// the status is 200 and a later error arrives as the final SSE event. Default is 15000. 0 disables keep-alives,
        /// so a closed stream is noticed only at the next write (a progress or log notification, or the response).
        /// Minimum is 0; maximum is 600000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 0 to 600000.</exception>
        public int ResponseKeepAliveMs
        {
            get => _ResponseKeepAliveMs;
            set
            {
                if (value < 0 || value > 600000) throw new ArgumentOutOfRangeException(nameof(value), "Response keep-alive interval must be between 0 and 600000 ms.");
                _ResponseKeepAliveMs = value;
            }
        }

        /// <summary>
        /// Gets or sets how many recent events of each resumable SSE stream on the MCP endpoint are kept for replay:
        /// <c>GET</c> streams and the SSE response streams of POST requests on a session. Every event on such a stream
        /// carries an ID of the form <c>{streamId}-{sequence}</c>; on sessions that negotiated 2025-11-25 or later each
        /// stream starts with a priming event (an ID and an empty <c>data</c> field), as that revision recommends. A client
        /// that reconnects with <c>GET</c> and <c>Last-Event-ID</c> receives the retained events after that ID, on the
        /// same stream; IDs from another session or an unknown stream start a new stream. Each session keeps its most
        /// recent <see cref="MaxResumableStreamsPerSession"/> streams. Default is 100. Minimum is 0 (IDs are still sent,
        /// but nothing is replayed); maximum is 10000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 0 to 10000.</exception>
        public int SseReplayBufferSize
        {
            get => _SseReplayBufferSize;
            set
            {
                if (value < 0 || value > 10000) throw new ArgumentOutOfRangeException(nameof(value), "SSE replay buffer size must be between 0 and 10000.");
                _SseReplayBufferSize = value;
            }
        }

        /// <summary>
        /// Gets or sets the reconnection delay in milliseconds sent in the <c>retry</c> field of the priming event that
        /// starts each resumable SSE stream on sessions that negotiated 2025-11-25 or later (earlier revisions define no
        /// priming event), and of a GET stream resumed with <c>Last-Event-ID</c> on any revision. Clients wait this long
        /// before reconnecting after the stream closes.
        /// Default is 1000. Minimum is 0; maximum is 600000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 0 to 600000.</exception>
        public int SseRetryIntervalMs
        {
            get => _SseRetryIntervalMs;
            set
            {
                if (value < 0 || value > 600000) throw new ArgumentOutOfRangeException(nameof(value), "SSE retry interval must be between 0 and 600000 ms.");
                _SseRetryIntervalMs = value;
            }
        }

        /// <summary>
        /// Obsolete; always true. Since v2.1.4 handshake-era sessions are created only by a successful
        /// <c>initialize</c>, as the MCP Streamable HTTP specification requires, and this setting has no effect:
        /// <list type="bullet">
        /// <item><description>A session is created, <see cref="ClientConnected"/> is raised, and the <c>MCP-Session-Id</c> header is returned only when <c>initialize</c> succeeds. A rejected <c>initialize</c> creates nothing.</description></item>
        /// <item><description>A POST to the MCP endpoint without <c>MCP-Session-Id</c> is rejected with HTTP 400, except <c>initialize</c>.</description></item>
        /// <item><description>A POST to the JSON-RPC endpoint without <c>MCP-Session-Id</c> is served on a temporary connection that is never registered, and no session header is returned.</description></item>
        /// </list>
        /// Session IDs are always generated by the server, a request carrying an <c>MCP-Session-Id</c> the server does
        /// not know (never issued, expired, or terminated) is rejected with HTTP 404, and a failed request never
        /// creates a session. The stateless <c>2026-07-28</c> revision never uses sessions. Clients that opened a
        /// session with <c>ping</c> (<see cref="McpHttpClient"/> from Voltaic 2.0.0 and earlier) must be upgraded.
        /// Setting this property is ignored.
        /// </summary>
        [Obsolete("Sessions are created only by initialize, as the MCP specification requires. This property always returns true and setting it has no effect.")]
        public bool RequireInitializedSessions
        {
            get => true;
            set { }
        }

        /// <summary>
        /// Gets or sets whether CORS (Cross-Origin Resource Sharing) headers are sent.
        /// When enabled, a request from a browser origin that <see cref="OriginPolicy"/> allows receives
        /// <c>Access-Control-Allow-Origin</c> set to that origin (never <c>*</c>), <c>Vary: Origin</c>, and the
        /// <see cref="CorsHeaders"/>. Requests without an <c>Origin</c> header receive no CORS headers.
        /// This setting never widens access: origins the policy rejects get HTTP 403 whether CORS is on or off.
        /// Default is true.
        /// </summary>
        public bool EnableCors
        {
            get => _EnableCors;
            set => _EnableCors = value;
        }

        /// <summary>
        /// Additional CORS headers sent to allowed browser origins when <see cref="EnableCors"/> is true.
        /// Defaults: <c>Access-Control-Allow-Methods: GET, POST, DELETE, OPTIONS</c>, an explicit
        /// <c>Access-Control-Allow-Headers</c> list (including <c>Authorization</c> and the MCP headers; on a preflight
        /// that names the headers it wants, those names are allowed instead, so custom headers such as
        /// <c>X-API-Key</c> or <c>Mcp-Param-*</c> work),
        /// <c>Access-Control-Expose-Headers: Mcp-Session-Id, MCP-Protocol-Version, WWW-Authenticate</c> (so browser
        /// clients can read the session and the OAuth challenge), and
        /// <c>Access-Control-Max-Age: 86400</c>. An <c>Access-Control-Allow-Origin</c> or <c>Vary</c> entry is
        /// ignored, because the allowed origin is always echoed; use <see cref="OriginPolicy"/> to choose origins.
        /// Setting null stores an empty dictionary.
        /// </summary>
        public Dictionary<string, string> CorsHeaders
        {
            get => _CorsHeaders;
            set => _CorsHeaders = (value != null ? value : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Gets or sets the policy that decides which browser origins may call the server. The MCP
        /// specification requires servers to validate <c>Origin</c> on every request to prevent DNS rebinding
        /// and cross-site calls. Requests whose origin the policy rejects receive HTTP 403 with no CORS headers,
        /// before routing, preflight handling, or authentication. The default allows requests without an
        /// <c>Origin</c> header and loopback origins; add browser origins to <see cref="OriginPolicy.AllowedOrigins"/>.
        /// Setting null restores the default policy.
        /// </summary>
        public OriginPolicy OriginPolicy
        {
            get => _OriginPolicy;
            set => _OriginPolicy = value ?? new OriginPolicy();
        }

        /// <summary>
        /// Gets or sets the OAuth 2.0 Protected Resource Metadata (RFC 9728) document the server publishes.
        /// The MCP authorization specification requires servers that use OAuth to publish it so clients can find
        /// the authorization server. When set, a GET to the well-known URL derived from
        /// <see cref="McpProtectedResourceMetadata.Resource"/> (RFC 9728 section 3.3: <see cref="McpProtocol.ProtectedResourceMetadataPath"/>
        /// followed by the resource's path, for example <c>/.well-known/oauth-protected-resource/mcp</c> for
        /// <c>https://host/mcp</c>, or the bare path for a resource without one) returns the document as JSON, without
        /// calling <see cref="AuthenticationHandler"/>; the loopback and origin checks still apply. Other forms of the
        /// path are not served, because a client must reject a document whose resource does not match the URL it
        /// fetched. Every Bearer challenge the server sends that lacks <c>resource_metadata</c> gets that URL added, so
        /// pass null as the URL to <see cref="AuthenticationResult.BearerChallenge(string?, string?, string?, string?)"/>.
        /// Default is null, which serves nothing at those paths (HTTP 404).
        /// </summary>
        /// <exception cref="ArgumentException">Thrown when the value's <see cref="McpProtectedResourceMetadata.Resource"/> is empty or not an absolute https (or http) URL without a fragment, or it has no <see cref="McpProtectedResourceMetadata.AuthorizationServers"/>.</exception>
        public McpProtectedResourceMetadata? ProtectedResourceMetadata
        {
            get => _ProtectedResourceMetadata;
            set
            {
                if (value != null)
                {
                    if (String.IsNullOrWhiteSpace(value.Resource))
                        throw new ArgumentException("Protected resource metadata requires a resource identifier.", nameof(value));
                    // RFC 9728: the resource identifier is an https URL (http is accepted for local development) with no
                    // fragment; the metadata URL, and every challenge's resource_metadata, is derived from it.
                    if (!Uri.TryCreate(value.Resource, UriKind.Absolute, out Uri? resourceUri)
                        || (resourceUri.Scheme != Uri.UriSchemeHttps && resourceUri.Scheme != Uri.UriSchemeHttp)
                        || !String.IsNullOrEmpty(resourceUri.Fragment))
                        throw new ArgumentException($"The resource identifier '{value.Resource}' must be an absolute https (or http) URL without a fragment.", nameof(value));
                    if (value.AuthorizationServers.Count == 0 || value.AuthorizationServers.Any(String.IsNullOrWhiteSpace))
                        throw new ArgumentException("Protected resource metadata requires at least one authorization server, and entries must not be empty.", nameof(value));
                }

                _ProtectedResourceMetadata = value;
            }
        }

        /// <summary>
        /// Gets or sets whether only loopback clients are served. When true, a request whose remote address is
        /// not loopback (<c>127.0.0.0/8</c>, <c>::1</c>, or an IPv4-mapped loopback address) receives HTTP 403.
        /// Default is true when the server is constructed with a loopback host name (<c>localhost</c>,
        /// <c>127.x.x.x</c>, or <c>::1</c>) and false otherwise. This matters on Windows, where
        /// <see cref="HttpListener"/> (http.sys) listens on every interface for a <c>localhost</c> prefix and
        /// routes by the <c>Host</c> header, which a remote client can spoof. Bind to <c>+</c>, <c>*</c>, or a
        /// specific address to serve remote clients, or set this to false explicitly.
        /// </summary>
        public bool RestrictToLoopbackClients
        {
            get => _RestrictToLoopbackClients;
            set => _RestrictToLoopbackClients = value;
        }

        /// <summary>
        /// Gets the cancellation token source for the server.
        /// </summary>
        public CancellationTokenSource? TokenSource
        {
            get => _TokenSource;
        }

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
        /// Default is "Voltaic.Mcp.HttpServer".
        /// </summary>
        public string ServerName
        {
            get => _Endpoint.ServerName;
            set => _Endpoint.ServerName = value ?? "Voltaic.Mcp.HttpServer";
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
        /// Gets or sets how many SSE streams (GET streams and POST response streams) each session keeps for
        /// resumption with <c>Last-Event-ID</c>. When more are opened, the oldest is forgotten and can no longer be
        /// resumed. Default is 8. Minimum is 1; maximum is 1000. Applies to sessions created afterwards.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 1 to 1000.</exception>
        public int MaxResumableStreamsPerSession
        {
            get => _MaxResumableStreamsPerSession;
            set
            {
                if (value < 1 || value > 1000) throw new ArgumentOutOfRangeException(nameof(value), "MaxResumableStreamsPerSession must be between 1 and 1000.");
                _MaxResumableStreamsPerSession = value;
            }
        }

        /// <summary>
        /// Gets or sets whether the Voltaic-specific JSON-RPC endpoint (<c>rpcPath</c>, default <c>/rpc</c>) and its SSE
        /// endpoint (<c>eventsPath</c>, default <c>/events</c>) are served. Default is true. When false, only the
        /// Streamable HTTP endpoint (<c>mcpPath</c>) is served and the other two paths return 404. Set before
        /// <c>StartAsync</c> or at any time; takes effect for the next request.
        /// </summary>
        public bool EnableLegacyEndpoints
        {
            get => _EnableLegacyEndpoints;
            set => _EnableLegacyEndpoints = value;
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
        /// Gets or sets whether the server advertises the <c>io.modelcontextprotocol/tasks</c>
        /// extension in its capabilities (2026-07-28+). Default is false. Voltaic does not implement the
        /// <c>tasks/*</c> methods: set this to true only when the application registers them itself with
        /// <c>RegisterMethod</c>, because a server must not advertise a capability it does not support.
        /// </summary>
        public bool AdvertiseTasksExtension
        {
            get => _Endpoint.AdvertiseTasksExtension;
            set => _Endpoint.AdvertiseTasksExtension = value;
        }

        /// <summary>
        /// Gets or sets the cache lifetime in milliseconds applied to <c>tools/list</c>,
        /// <c>resources/list</c>, <c>resources/templates/list</c>, and <c>prompts/list</c> results
        /// (2026-07-28+). Null (the default) sends 0 (do not cache). Minimum is 0.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set to a negative value.</exception>
        public long? ListCacheTtlMs
        {
            get => _Endpoint.ListCacheTtlMs;
            set
            {
                if (value.HasValue && value.Value < 0) throw new ArgumentOutOfRangeException(nameof(value), "ttlMs must be zero or greater.");
                _Endpoint.ListCacheTtlMs = value;
            }
        }

        /// <summary>
        /// Gets or sets the cache scope (for example <c>public</c> or <c>private</c>) applied to
        /// list results (2026-07-28+). Null (the default) omits caching guidance.
        /// </summary>
        /// <exception cref="ArgumentException">Thrown when set to anything other than null, "public", or "private".</exception>
        public string? ListCacheScope
        {
            get => _Endpoint.ListCacheScope;
            set
            {
                if (value != null && value != "public" && value != "private") throw new ArgumentException("cacheScope must be \"public\" or \"private\".", nameof(value));
                _Endpoint.ListCacheScope = value;
            }
        }

        /// <summary>
        /// Gets or sets an optional asynchronous authentication handler.
        /// When set, incoming HTTP requests that pass the loopback check (<see cref="RestrictToLoopbackClients"/>)
        /// and origin check (<see cref="OriginPolicy"/>) are passed through this handler before processing.
        /// If the handler returns an <see cref="AuthenticationResult"/> with <see cref="AuthenticationResult.IsAuthenticated"/> set to false,
        /// the server immediately returns the result's status code, <see cref="AuthenticationResult.Headers"/>
        /// (for example <c>WWW-Authenticate</c>), and error message without processing the request.
        /// When null (the default), no authentication is performed; requests are still subject to the loopback
        /// and origin checks.
        /// The handler receives the full <see cref="HttpListenerRequest"/> so it can inspect headers, query strings,
        /// client certificates, or any other request property needed for authentication.
        /// The handler is not called for the health check endpoint (<c>/</c>, unless an endpoint is mounted there), CORS
        /// preflight (<c>OPTIONS</c>), and <see cref="ProtectedResourceMetadata"/> at the well-known URL derived from its
        /// resource identifier (for example <c>/.well-known/oauth-protected-resource/mcp</c>), so clients can check
        /// connectivity and discover the authorization server. Every other request, including
        /// <c>ping</c>, must authenticate, as MCP authorization requires (since v2.1.4; earlier versions answered
        /// a <c>ping</c> that failed authentication).
        /// Authenticated requests run through exactly the same MCP protocol pipeline as unauthenticated
        /// ones (version resolution, stateless 2026-07-28 routing, batching rules, and session tracking),
        /// so setting a handler never changes protocol behavior.
        /// </summary>
        public Func<HttpListenerRequest, Task<AuthenticationResult>>? AuthenticationHandler
        {
            get => _AuthenticationHandler;
            set => _AuthenticationHandler = value;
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
        private readonly string _RpcPath;
        private readonly string _EventsPath;
        private readonly string _McpPath;
        private HttpListener? _Listener;
        private CancellationTokenSource? _TokenSource;
        private readonly ConcurrentDictionary<string, ClientConnection> _Sessions;
        private readonly ConcurrentDictionary<string, string> _SessionVersions = new ConcurrentDictionary<string, string>();
        private readonly Dictionary<string, Func<RpcParameters?, CancellationToken, Task<object>>> _Methods;
        private readonly McpEndpoint _Endpoint;
        private readonly McpMessageProcessor _Processor;
        private int _ResponseKeepAliveMs = 15000;
        private volatile bool _EnableLegacyEndpoints = true;
        private Task? _CleanupTask;
        private int _SessionTimeoutSeconds = 300; // 5 minutes
        private int _MaxMessageSize = 16 * 1024 * 1024;
        private int _MaxSessions = 10000;
        private int _MaxSessionsPerClient = 100;
        private int _MaxQueueSize = 100;
        private int _SseReplayBufferSize = 100;
        private int _SseRetryIntervalMs = 1000;
        private readonly ConcurrentDictionary<string, SseSessionStreams> _SseStreams = new ConcurrentDictionary<string, SseSessionStreams>(StringComparer.Ordinal);
        private int _MaxResumableStreamsPerSession = 8;
        private bool _EnableCors = true;
        private Dictionary<string, string> _CorsHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Access-Control-Allow-Methods", "GET, POST, DELETE, OPTIONS" },
            { "Access-Control-Allow-Headers", HttpAccessGuard.DefaultAllowHeaders },
            { "Access-Control-Expose-Headers", "Mcp-Session-Id, MCP-Protocol-Version, WWW-Authenticate" },
            { "Access-Control-Max-Age", "86400" }
        };
        private OriginPolicy _OriginPolicy = new OriginPolicy();
        private bool _RestrictToLoopbackClients;
        private McpProtectedResourceMetadata? _ProtectedResourceMetadata;
        private Func<HttpListenerRequest, Task<AuthenticationResult>>? _AuthenticationHandler;
        private volatile bool _IsStopping = false;
        private bool _IsDisposed = false;
        // The heartbeat of an idle stream, which also keeps its session alive: at most 30 seconds, and a third of the
        // session timeout when that is shorter.
        private TimeSpan _SseHeartbeatInterval => TimeSpan.FromSeconds(Math.Clamp(_SessionTimeoutSeconds / 3, 2, 30));
        private static readonly byte[] _SseConnectedPrelude = Encoding.UTF8.GetBytes(": connected\n\n");
        private static readonly byte[] _SseKeepAliveComment = Encoding.UTF8.GetBytes(": keep-alive\n\n");

        /// <summary>
        /// Initializes a new instance of the <see cref="McpHttpServer"/> class.
        /// </summary>
        /// <param name="hostname">The hostname to listen on. Use <c>*</c> or <c>+</c> for all interfaces (requires admin or root privileges). A loopback name (<c>localhost</c>, <c>127.0.0.1</c>, <c>::1</c>) serves loopback clients only; see <see cref="RestrictToLoopbackClients"/>.</param>
        /// <param name="port">The port number to listen on. Must be between 0 and 65535.</param>
        /// <param name="rpcPath">The URL path for JSON-RPC requests. Default is "/rpc".</param>
        /// <param name="eventsPath">The URL path for Server-Sent Events connections. Default is "/events".</param>
        /// <param name="includeDiagnosticTools">
        /// True to also publish the diagnostic tools <c>echo</c> and <c>getTime</c> in <c>tools/list</c>.
        /// Default is false, so the server publishes only the tools the application registers. The MCP protocol
        /// methods (<c>initialize</c>, <c>ping</c>, <c>tools/*</c>, <c>resources/*</c>, <c>prompts/*</c>, and so on)
        /// are always registered regardless of this value.
        /// </param>
        /// <param name="mcpPath">The URL path for the MCP Streamable HTTP endpoint. Default is "/mcp". Set to null to disable.</param>
        /// <exception cref="ArgumentNullException">Thrown when the hostname is null or empty.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the port is invalid.</exception>
        public McpHttpServer(string hostname, int port, string rpcPath = "/rpc", string eventsPath = "/events", bool includeDiagnosticTools = false, string? mcpPath = "/mcp")
        {
            if (String.IsNullOrEmpty(hostname)) throw new ArgumentNullException(nameof(hostname));
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));

            _Hostname = hostname;
            _Port = port;
            _RestrictToLoopbackClients = LoopbackAddresses.IsLoopbackHostname(hostname);
            _RpcPath = String.IsNullOrEmpty(rpcPath) ? "/rpc" : rpcPath;
            _EventsPath = String.IsNullOrEmpty(eventsPath) ? "/events" : eventsPath;
            _McpPath = mcpPath ?? "";
            _Sessions = new ConcurrentDictionary<string, ClientConnection>();
            _Methods = new Dictionary<string, Func<RpcParameters?, CancellationToken, Task<object>>>();
            _Endpoint = new McpEndpoint("Voltaic.Mcp.HttpServer");
            _Endpoint.ErrorLog = LogMessage;
            // Registration changes are announced to initialized clients (notifications/{kind}/list_changed).
            _Endpoint.ListChanged = kind =>
            {
                if (!_Endpoint.SupportsListChangedNotifications) return;
                _ = McpServerNotifications.ListChangedAsync(_Endpoint.Subscriptions, Sessions(), "notifications/" + kind + "/list_changed", CancellationToken.None);
            };
            _Processor = new McpMessageProcessor(_Endpoint, _Methods, LogMessage, VoltaicTelemetryNames.TransportHttp)
            {
                RequestReceived = (request, session) =>
                {
                    if (session.Owner is ClientConnection client) RaiseRequestReceived(new ServerPendingRequest(request.Id, client, request));
                },
                ResponseProduced = (request, response, session) =>
                {
                    if (session.Owner is ClientConnection client) RaiseResponseSent(client, request == null ? null : new ServerPendingRequest(request.Id, client, request), response);
                }
            };

            RegisterProtocolMethods();
            if (includeDiagnosticTools) RegisterDiagnosticTools();
        }

        /// <summary>
        /// Starts the HTTP server and begins listening for requests asynchronously.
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
                // The root prefix covers every path; each endpoint path is added once (an endpoint at / needs none).
                listener.Prefixes.Add($"http://{_Hostname}:{_Port}/");
                HashSet<string> endpointPaths = new HashSet<string>(StringComparer.Ordinal);
                foreach (string endpoint in new[] { _RpcPath, _EventsPath, _McpPath })
                {
                    string trimmed = (endpoint ?? String.Empty).TrimEnd('/');
                    if (trimmed.Length > 0 && endpointPaths.Add(trimmed)) listener.Prefixes.Add($"http://{_Hostname}:{_Port}{trimmed}/");
                }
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

                // Start session cleanup task
                _CleanupTask = Task.Run(() => CleanupSessionsLoop(_TokenSource.Token));
                VoltaicInstruments.TrackSessionCapacity(this, () => _MaxSessions);

                LogMessage($"HTTP server started on port {_Port}");
                LogMessage($"RPC endpoint: {_RpcPath}");
                LogMessage($"SSE endpoint: {_EventsPath}");
                if (!String.IsNullOrEmpty(_McpPath))
                    LogMessage($"MCP Streamable HTTP endpoint: {_McpPath}");

                CancellationToken serverToken = _TokenSource.Token;
                while (!serverToken.IsCancellationRequested)
                {
                    HttpListenerContext? context = await AcceptContextAsync(serverToken).ConfigureAwait(false);
                    if (context != null)
                    {
                        _ = Task.Run(() => HandleRequestAsync(context, serverToken));
                    }
                }
            }
            catch (Exception ex) when (_IsStopping && (ex is ObjectDisposedException || ex is OperationCanceledException || ex is HttpListenerException))
            {
                // Stopping.
            }
            catch (Exception ex)
            {
                LogMessage($"Server error: {ex.Message}");
            }
        }

        /// <summary>
        /// Stops the server and closes all active sessions.
        /// </summary>
        public void Stop()
        {
            if (_IsStopping) return;
            _IsStopping = true;

            // Open subscriptions/listen streams end gracefully, with their completion results, before the connections close.
            _Endpoint.Subscriptions.CloseAllAndWait(TimeSpan.FromSeconds(1));
            _TokenSource?.Cancel();

            VoltaicInstruments.TrackSessionCapacity(this, null);
            foreach (ClientConnection connection in _Sessions.Values)
            {
                VoltaicInstruments.SessionClosed(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, "server_stopped", connection.TelemetryStart);
                (connection.ProtocolState as McpSessionState)?.CancelAll();
                connection.Dispose();
            }
            _Sessions.Clear();
            _SessionVersions.Clear();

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
        /// Releases all resources used by the <see cref="McpHttpServer"/>.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases the unmanaged resources used by the <see cref="McpHttpServer"/> and optionally releases the managed resources.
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

        private void RaiseResponseSent(ClientConnection connection, ServerPendingRequest? pendingRequest, JsonRpcResponse response)
        {
            // Invoke each handler individually to ensure exception isolation
            if (ResponseSent != null)
            {
                JsonRpcResponseEventArgs eventArgs;
                if (pendingRequest != null)
                {
                    eventArgs = new JsonRpcResponseEventArgs(pendingRequest, response);
                }
                else
                {
                    // Create a minimal request for error cases where we don't have a pendingRequest
                    JsonRpcRequest dummyRequest = new JsonRpcRequest { Method = "unknown", Id = response.Id };
                    eventArgs = new JsonRpcResponseEventArgs(connection, dummyRequest, response, DateTime.UtcNow);
                }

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
