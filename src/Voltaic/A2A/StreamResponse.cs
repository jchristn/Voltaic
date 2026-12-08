namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One event on an A2A stream (<c>SendStreamingMessage</c> or <c>SubscribeToTask</c>). Exactly one payload
    /// should be set. Instances are not thread-safe.
    /// </summary>
    public class StreamResponse
    {
        /// <summary>
        /// Gets or sets a task snapshot. Null when another payload is used.
        /// </summary>
        public AgentTask? Task { get; set; }

        /// <summary>
        /// Gets or sets a message from the agent. Null when another payload is used.
        /// </summary>
        public Message? Message { get; set; }

        /// <summary>
        /// Gets or sets a task status change. Null when another payload is used.
        /// </summary>
        public TaskStatusUpdateEvent? StatusUpdate { get; set; }

        /// <summary>
        /// Gets or sets an artifact update. Null when another payload is used.
        /// </summary>
        public TaskArtifactUpdateEvent? ArtifactUpdate { get; set; }

        /// <summary>
        /// Gets which payload is set, checked in the order task, message, status update, artifact update;
        /// <see cref="StreamResponseCase.None"/> when none is. Not serialized.
        /// </summary>
        [JsonIgnore]
        public StreamResponseCase PayloadCase =>
            Task != null ? StreamResponseCase.Task :
            Message != null ? StreamResponseCase.Message :
            StatusUpdate != null ? StreamResponseCase.StatusUpdate :
            ArtifactUpdate != null ? StreamResponseCase.ArtifactUpdate :
            StreamResponseCase.None;
    }
}
