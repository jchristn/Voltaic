namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using Voltaic.Core;

    /// <summary>
    /// A unit of work an agent performs, with its status, message history, and artifacts. Named <c>AgentTask</c> to
    /// avoid a clash with <see cref="System.Threading.Tasks.Task"/>. Instances are not thread-safe.
    /// </summary>
    public class AgentTask
    {
        /// <summary>
        /// Gets or sets the server-generated task identifier. Default is an empty string.
        /// </summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the conversation context the task belongs to. Default is an empty string.
        /// </summary>
        public string ContextId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the current task status. Default is a status with <see cref="TaskState.Unspecified"/>.
        /// </summary>
        public TaskStatus Status { get; set; } = new TaskStatus();

        /// <summary>
        /// Gets or sets the messages exchanged for the task, oldest first. Null when history is not included.
        /// </summary>
        public List<Message>? History { get; set; }

        /// <summary>
        /// Gets or sets the artifacts the task has produced. Null when none are included.
        /// </summary>
        public List<Artifact>? Artifacts { get; set; }

        /// <summary>
        /// Gets or sets optional task metadata. Null when none.
        /// </summary>
        public Dictionary<string, object?>? Metadata { get; set; }

        /// <summary>
        /// Returns the task with its history limited to the most recent <paramref name="historyLength"/> messages,
        /// as the A2A <c>historyLength</c> request parameter requires. The original instance is not modified.
        /// </summary>
        /// <param name="historyLength">
        /// The maximum number of history messages to keep. Null (or a task without history) returns this same instance
        /// unchanged. Zero or a negative value returns a copy with an empty history.
        /// </param>
        /// <returns>This instance when no trimming applies; otherwise a trimmed deep copy.</returns>
        public AgentTask WithHistoryTrimmedTo(int? historyLength)
        {
            if (historyLength == null || History == null)
            {
                return this;
            }

            AgentTask clone = Clone();
            clone.History = historyLength.Value <= 0
                ? new List<Message>()
                : clone.History?.Skip(Math.Max(0, clone.History.Count - historyLength.Value)).ToList();
            return clone;
        }

        /// <summary>
        /// Creates a deep copy of the task by round-tripping it through JSON with <see cref="A2AJson.DefaultOptions"/>.
        /// Values in <see cref="Metadata"/> and <see cref="Part.Data"/> come back as <see cref="JsonElement"/> instances.
        /// </summary>
        /// <returns>A new, independent task instance.</returns>
        public AgentTask Clone()
        {
            string json = VoltaicJsonSerializer.Serialize(this, A2AJson.DefaultOptions);
            return VoltaicJsonSerializer.Deserialize<AgentTask>(json, A2AJson.DefaultOptions) ?? new AgentTask();
        }
    }
}
