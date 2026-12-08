namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// A streaming event reporting a task status change. Instances are not thread-safe.
    /// </summary>
    public class TaskStatusUpdateEvent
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
        /// Gets or sets the new task status. Default is a status with <see cref="TaskState.Unspecified"/>.
        /// </summary>
        public TaskStatus Status { get; set; } = new TaskStatus();

        /// <summary>
        /// Gets or sets optional event metadata. Null when none.
        /// </summary>
        public Dictionary<string, object?>? Metadata { get; set; }
    }
}
