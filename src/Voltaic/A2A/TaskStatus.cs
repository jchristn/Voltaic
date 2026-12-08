namespace Voltaic.A2A
{
    using System;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// The current status of a task: its state, an optional message, and when the state was set.
    /// Instances are not thread-safe.
    /// </summary>
    public class TaskStatus
    {
        /// <summary>
        /// Gets or sets the task state. Default is <see cref="TaskState.Unspecified"/>.
        /// </summary>
        public TaskState State { get; set; }

        /// <summary>
        /// Gets or sets an optional message describing the status, for example the question for
        /// <see cref="TaskState.InputRequired"/>. Null when none.
        /// </summary>
        public Message? Message { get; set; }

        /// <summary>
        /// Gets or sets when the status was set. Null when not recorded.
        /// </summary>
        public DateTimeOffset? Timestamp { get; set; }
    }
}
