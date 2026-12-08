namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// One endpoint an agent serves: its URL, protocol binding, and A2A protocol version. Instances are not thread-safe.
    /// </summary>
    public class AgentInterface
    {
        /// <summary>
        /// Gets or sets the absolute URL of the endpoint. Default is an empty string.
        /// </summary>
        public string Url { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the protocol binding served at <see cref="Url"/>: <c>JSONRPC</c>, <c>HTTP+JSON</c>, or
        /// <c>GRPC</c>. Default is <c>JSONRPC</c>.
        /// </summary>
        public string ProtocolBinding { get; set; } = "JSONRPC";

        /// <summary>
        /// Gets or sets an optional tenant identifier that requests to this interface must carry. Null when the
        /// interface is not multi-tenant.
        /// </summary>
        public string? Tenant { get; set; }

        /// <summary>
        /// Gets or sets the A2A protocol version served at this interface. Default is <see cref="A2AProtocol.ProtocolVersion"/>.
        /// </summary>
        public string ProtocolVersion { get; set; } = A2AProtocol.ProtocolVersion;
    }
}
