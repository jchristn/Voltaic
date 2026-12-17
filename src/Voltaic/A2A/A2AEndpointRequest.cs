namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using Voltaic.Core;

    /// <summary>
    /// One HTTP request for <see cref="A2AEndpoint.HandleAsync"/>, filled in by the web server that received it. The host does
    /// its own authentication, TLS, CORS, and origin checks first. Not thread-safe.
    /// </summary>
    public sealed class A2AEndpointRequest
    {
        private string _Method = "GET";
        private string _Path = "/";
        private string _Query = String.Empty;
        private string _AgentId = String.Empty;
        private Stream _Body = Stream.Null;

        /// <summary>
        /// Gets or sets the HTTP method, in upper case. Default is <c>GET</c>; never null.
        /// </summary>
        public string Method
        {
            get => _Method;
            set => _Method = String.IsNullOrEmpty(value) ? "GET" : value;
        }

        /// <summary>
        /// Gets or sets the request path below the path the endpoint is mounted at, percent-encoded as it arrived and without
        /// the query, for example <c>/tasks/42</c>. Default is <c>/</c>; never null.
        /// </summary>
        public string Path
        {
            get => _Path;
            set => _Path = String.IsNullOrEmpty(value) ? "/" : value.StartsWith("/", StringComparison.Ordinal) ? value : "/" + value;
        }

        /// <summary>
        /// Gets or sets the raw query string, with or without the leading <c>?</c>. Default is an empty string; never null.
        /// </summary>
        public string Query
        {
            get => _Query;
            set => _Query = value ?? String.Empty;
        }

        /// <summary>
        /// Gets the request headers, with case-insensitive names. Join repeated headers with commas. Agent handlers and stores
        /// can read them through <see cref="A2ACallContext.Headers"/>.
        /// </summary>
        public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets or sets the request body. Default is an empty stream; never null. The endpoint reads it asynchronously and does
        /// not dispose it.
        /// </summary>
        public Stream Body
        {
            get => _Body;
            set => _Body = value ?? Stream.Null;
        }

        /// <summary>
        /// Gets or sets the caller the host authenticated. Null (the default) means the host did not authenticate the request.
        /// Refuse a request whose authentication failed before it gets here: the endpoint does not accept a result with
        /// <see cref="AuthenticationResult.IsAuthenticated"/> false.
        /// </summary>
        public AuthenticationResult? Caller { get; set; }

        /// <summary>
        /// Gets or sets the ID of the agent the request addresses, when the host's own route names it. Default is an empty
        /// string, which leaves it to <see cref="A2AEndpoint.AgentsPath"/> and the resolver; never null.
        /// </summary>
        public string AgentId
        {
            get => _AgentId;
            set => _AgentId = value ?? String.Empty;
        }
    }
}
