namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The result of <c>SendMessage</c>: either a task (for work that is tracked) or a direct message reply.
    /// Exactly one payload should be set. Instances are not thread-safe.
    /// </summary>
    public class SendMessageResponse
    {
        /// <summary>
        /// Gets or sets the task the message created or continued. Null when the agent replied with a message.
        /// </summary>
        public AgentTask? Task { get; set; }

        /// <summary>
        /// Gets or sets the agent's direct reply. Null when the agent returned a task.
        /// </summary>
        public Message? Message { get; set; }

        /// <summary>
        /// Gets which payload is set, preferring <see cref="Task"/>; <see cref="SendMessageResponseCase.None"/> when
        /// neither is. Not serialized.
        /// </summary>
        [JsonIgnore]
        public SendMessageResponseCase PayloadCase =>
            Task != null ? SendMessageResponseCase.Task :
            Message != null ? SendMessageResponseCase.Message :
            SendMessageResponseCase.None;
    }
}
