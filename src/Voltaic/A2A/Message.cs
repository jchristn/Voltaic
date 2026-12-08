namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// One communication turn between a client and an agent. Instances are not thread-safe.
    /// </summary>
    public class Message
    {
        /// <summary>
        /// Gets or sets who sent the message. Default is <see cref="Role.Unspecified"/>.
        /// </summary>
        public Role Role { get; set; }

        /// <summary>
        /// Gets or sets the message content. Default is an empty list.
        /// </summary>
        public List<Part> Parts { get; set; } = new List<Part>();

        /// <summary>
        /// Gets or sets the sender-generated message identifier. Default is an empty string.
        /// </summary>
        public string MessageId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the conversation context the message belongs to. Null lets the agent assign or infer one.
        /// </summary>
        public string? ContextId { get; set; }

        /// <summary>
        /// Gets or sets the task the message continues. Null starts a new task (or needs none).
        /// </summary>
        public string? TaskId { get; set; }

        /// <summary>
        /// Gets or sets identifiers of other tasks the message refers to for context. Null when none.
        /// </summary>
        public List<string>? ReferenceTaskIds { get; set; }

        /// <summary>
        /// Gets or sets the URIs of extensions that apply to this message. Null when none.
        /// </summary>
        public List<string>? Extensions { get; set; }

        /// <summary>
        /// Gets or sets optional message metadata. Null when none.
        /// </summary>
        public Dictionary<string, object?>? Metadata { get; set; }
    }
}
