namespace Voltaic.Mcp
{
    using System;
    using Voltaic.Core;

    /// <summary>
    /// A <c>tools/call</c> for a name that is not registered, passed to a server's <c>UnknownToolHandler</c>.
    /// Instances are immutable and therefore thread-safe.
    /// </summary>
    public sealed class McpUnknownToolCall
    {
        /// <summary>
        /// Gets the tool name exactly as the client sent it. Never null, empty, or whitespace. Untrusted input: it may
        /// be any length and contain any characters.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets the arguments of the call, or null when the client sent none. Always a JSON object when present. They
        /// were not checked against any schema.
        /// </summary>
        public RpcParameters? Arguments { get; init; }

        /// <summary>
        /// Gets the MCP protocol revision of the call (for example <c>2025-11-25</c>), or null when none was negotiated.
        /// </summary>
        public string? ProtocolVersion { get; init; }

        /// <summary>
        /// Gets the authenticated caller, the same value a tool handler reads from <see cref="RpcCallContext.Current"/>.
        /// Null when the transport has no authentication handler.
        /// </summary>
        public RpcCallContext? Caller { get; init; }

        /// <summary>
        /// Initializes a new instance of the <see cref="McpUnknownToolCall"/> class. Servers create instances; create one
        /// yourself to test a handler.
        /// </summary>
        /// <param name="name">The tool name the client sent. Must not be null or empty.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="name"/> is null or empty.</exception>
        public McpUnknownToolCall(string name)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            Name = name;
        }
    }
}
