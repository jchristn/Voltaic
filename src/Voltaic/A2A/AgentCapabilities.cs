namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Optional A2A protocol features an agent supports. A null value means the capability is not declared
    /// (treated as unsupported). Instances are not thread-safe.
    /// </summary>
    public class AgentCapabilities
    {
        /// <summary>
        /// Gets or sets whether the agent supports streaming responses (<c>SendStreamingMessage</c> and
        /// <c>SubscribeToTask</c>). Null when not declared.
        /// </summary>
        public bool? Streaming { get; set; }

        /// <summary>
        /// Gets or sets whether the agent supports push notification configuration for tasks. Null when not declared.
        /// </summary>
        public bool? PushNotifications { get; set; }

        /// <summary>
        /// Gets or sets whether the agent records task state transition history. Null when not declared.
        /// </summary>
        public bool? StateTransitionHistory { get; set; }

        /// <summary>
        /// Gets or sets whether the agent serves an authenticated extended Agent Card. Null when not declared.
        /// </summary>
        public bool? ExtendedAgentCard { get; set; }

        /// <summary>
        /// Gets or sets the protocol extensions the agent supports. Null when none are declared.
        /// </summary>
        public List<AgentExtension>? Extensions { get; set; }
    }
}
