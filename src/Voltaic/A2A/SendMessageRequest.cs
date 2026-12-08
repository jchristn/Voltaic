namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Parameters of <c>SendMessage</c> and <c>SendStreamingMessage</c>. Instances are not thread-safe.
    /// </summary>
    public class SendMessageRequest
    {
        /// <summary>
        /// Gets or sets the tenant the request targets. Null for single-tenant agents.
        /// </summary>
        public string? Tenant { get; set; }

        /// <summary>
        /// Gets or sets the message to send. Default is an empty message.
        /// </summary>
        public Message Message { get; set; } = new Message();

        /// <summary>
        /// Gets or sets optional send behavior (output modes, push notifications, history length, blocking).
        /// Null uses the defaults.
        /// </summary>
        public SendMessageConfiguration? Configuration { get; set; }

        /// <summary>
        /// Gets or sets optional request metadata. Null when none.
        /// </summary>
        public Dictionary<string, object?>? Metadata { get; set; }
    }
}
