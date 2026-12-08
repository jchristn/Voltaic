namespace Voltaic.A2A
{
    using System;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Parameters of <c>ListTasks</c>. Every filter is optional. Instances are not thread-safe.
    /// </summary>
    public class ListTasksRequest
    {
        /// <summary>
        /// Gets or sets the tenant the request targets. Null for single-tenant agents.
        /// </summary>
        public string? Tenant { get; set; }

        /// <summary>
        /// Gets or sets a context to list tasks for. Null lists tasks from all contexts.
        /// </summary>
        public string? ContextId { get; set; }

        /// <summary>
        /// Gets or sets a task state to filter by. Null includes all states.
        /// </summary>
        public TaskState? Status { get; set; }

        /// <summary>
        /// Gets or sets the maximum number of tasks per page. Null uses the server default.
        /// </summary>
        public int? PageSize { get; set; }

        /// <summary>
        /// Gets or sets the <see cref="ListTasksResponse.NextPageToken"/> of a previous page. Null starts at the first page.
        /// </summary>
        public string? PageToken { get; set; }

        /// <summary>
        /// Gets or sets the maximum number of history messages to include per task. Null uses the server default.
        /// </summary>
        public int? HistoryLength { get; set; }

        /// <summary>
        /// Gets or sets a lower bound on the tasks' status timestamp; only tasks updated after it are returned.
        /// Null applies no bound.
        /// </summary>
        public DateTimeOffset? StatusTimestampAfter { get; set; }

        /// <summary>
        /// Gets or sets whether artifacts are included in the returned tasks. Null uses the server default.
        /// </summary>
        public bool? IncludeArtifacts { get; set; }
    }
}
