namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// A streaming event delivering a new or updated task artifact, possibly in chunks. Instances are not thread-safe.
    /// </summary>
    public class TaskArtifactUpdateEvent
    {
        /// <summary>
        /// Gets or sets the task the event belongs to. Default is an empty string.
        /// </summary>
        public string TaskId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the task's conversation context. Default is an empty string.
        /// </summary>
        public string ContextId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the artifact, or the chunk of it this event carries. Default is an empty artifact.
        /// </summary>
        public Artifact Artifact { get; set; } = new Artifact();

        /// <summary>
        /// Gets or sets whether the parts are appended to a previously sent artifact with the same identifier
        /// (true) or replace it (false). Default is false.
        /// </summary>
        public bool Append { get; set; }

        /// <summary>
        /// Gets or sets whether this is the final chunk of the artifact. Default is false.
        /// </summary>
        public bool LastChunk { get; set; }

        /// <summary>
        /// Gets or sets optional event metadata. Null when none.
        /// </summary>
        public Dictionary<string, object?>? Metadata { get; set; }
    }
}
