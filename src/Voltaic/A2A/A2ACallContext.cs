namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using Voltaic.Core;

    /// <summary>
    /// Describes who is making an A2A call and how: the authenticated caller, the agent and tenant it addresses, and the
    /// binding it arrived on. The endpoint passes it to the agent resolver, to every task store and push configuration store
    /// operation, and to the agent handler (<see cref="A2ARequestContext.Call"/>). Immutable and thread-safe, as long as
    /// <see cref="Caller"/> is not changed.
    /// </summary>
    public sealed class A2ACallContext
    {
        private static readonly IReadOnlyDictionary<string, string> _NoHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly IReadOnlyDictionary<string, string> _Headers = _NoHeaders;
        private readonly string _Tenant = String.Empty;
        private readonly string _AgentId = String.Empty;
        private readonly string _Binding = "in-process";
        private readonly string _ProtocolVersion = A2AProtocol.ProtocolVersion;

        /// <summary>
        /// Gets the context of a call the hosting application makes for itself. <see cref="IsHost"/> is true, so stores do not
        /// hide any tenant's or principal's tasks from it. It is used for in-process calls made without a context.
        /// </summary>
        public static A2ACallContext Host { get; } = new A2ACallContext { IsHost = true };

        /// <summary>
        /// Gets the caller the host authenticated. Null when the call was not authenticated.
        /// </summary>
        public AuthenticationResult? Caller { get; init; }

        /// <summary>
        /// Gets the authenticated principal, taken from <see cref="Caller"/>. Null when there is none.
        /// </summary>
        public string? Principal => Caller?.Principal;

        /// <summary>
        /// Gets the tenant the client named, from the request path or its <c>tenant</c> field. The client chooses this value:
        /// it selects what the call is about and proves nothing about who is calling, so check it against
        /// <see cref="Caller"/> before trusting it. Default is an empty string, which means no tenant; never null.
        /// </summary>
        public string Tenant
        {
            get => _Tenant;
            init => _Tenant = value ?? String.Empty;
        }

        /// <summary>
        /// Gets the ID of the agent the call addresses. Before the agent is resolved this is the ID the host or the request path
        /// supplied; afterwards it is <see cref="A2AAgent.Id"/>. Default is an empty string; never null.
        /// </summary>
        public string AgentId
        {
            get => _AgentId;
            init => _AgentId = value ?? String.Empty;
        }

        /// <summary>
        /// Gets the binding the call arrived on: <c>jsonrpc</c>, <c>http+json</c>, <c>grpc</c>, or <c>in-process</c> (the
        /// default).
        /// </summary>
        public string Binding
        {
            get => _Binding;
            init => _Binding = String.IsNullOrEmpty(value) ? "in-process" : value;
        }

        /// <summary>
        /// Gets the A2A protocol version the call is served as. Default is <see cref="A2AProtocol.ProtocolVersion"/>.
        /// </summary>
        public string ProtocolVersion
        {
            get => _ProtocolVersion;
            init => _ProtocolVersion = String.IsNullOrEmpty(value) ? A2AProtocol.ProtocolVersion : value;
        }

        /// <summary>
        /// Gets the request headers (gRPC metadata on gRPC), with case-insensitive names. They include credentials such as
        /// <c>Authorization</c>, so do not log them. Empty for in-process calls; never null.
        /// </summary>
        public IReadOnlyDictionary<string, string> Headers
        {
            get => _Headers;
            init => _Headers = value ?? _NoHeaders;
        }

        /// <summary>
        /// Gets whether the hosting application makes this call for itself rather than for a client. A store that separates
        /// callers should show such a call every task. Only <see cref="Host"/> has it set; requests never do.
        /// </summary>
        public bool IsHost { get; private init; }

        internal A2ACallContext With(string agentId, string tenant)
        {
            if (StringComparer.Ordinal.Equals(agentId, _AgentId) && StringComparer.Ordinal.Equals(tenant, _Tenant)) return this;
            return new A2ACallContext
            {
                Caller = Caller,
                Tenant = tenant,
                AgentId = agentId,
                Binding = _Binding,
                ProtocolVersion = _ProtocolVersion,
                Headers = _Headers,
                IsHost = IsHost
            };
        }
    }
}
