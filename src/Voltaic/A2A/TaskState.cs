namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The lifecycle state of an <see cref="AgentTask"/>. Serialized as the A2A wire names
    /// (<c>TASK_STATE_SUBMITTED</c>, <c>TASK_STATE_WORKING</c>, and so on). <see cref="Completed"/>,
    /// <see cref="Failed"/>, <see cref="Canceled"/>, and <see cref="Rejected"/> are terminal;
    /// <see cref="InputRequired"/> and <see cref="AuthRequired"/> are interrupted states awaiting the client.
    /// </summary>
    [JsonConverter(typeof(TaskStateJsonConverter))]
    public enum TaskState
    {
        /// <summary>
        /// The state is not specified.
        /// </summary>
        Unspecified = 0,

        /// <summary>
        /// The task was received and acknowledged but has not started.
        /// </summary>
        Submitted = 1,

        /// <summary>
        /// The agent is processing the task.
        /// </summary>
        Working = 2,

        /// <summary>
        /// The task finished successfully. Terminal.
        /// </summary>
        Completed = 3,

        /// <summary>
        /// The task finished with an error. Terminal.
        /// </summary>
        Failed = 4,

        /// <summary>
        /// The task was canceled. Terminal.
        /// </summary>
        Canceled = 5,

        /// <summary>
        /// The agent needs more input from the client to continue.
        /// </summary>
        InputRequired = 6,

        /// <summary>
        /// The agent declined to perform the task. Terminal.
        /// </summary>
        Rejected = 7,

        /// <summary>
        /// The client must authenticate (or provide additional credentials) to continue.
        /// </summary>
        AuthRequired = 8
    }
}
