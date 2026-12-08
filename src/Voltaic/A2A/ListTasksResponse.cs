namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// The result of <c>ListTasks</c>: one page of tasks. Instances are not thread-safe.
    /// </summary>
    public class ListTasksResponse
    {
        /// <summary>
        /// Gets or sets the tasks on this page. Default is an empty list.
        /// </summary>
        public List<AgentTask> Tasks { get; set; } = new List<AgentTask>();

        /// <summary>
        /// Gets or sets the token for the next page, or an empty string when this is the last page.
        /// </summary>
        public string NextPageToken { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the number of tasks on this page. Default is 0.
        /// </summary>
        public int PageSize { get; set; }

        /// <summary>
        /// Gets or sets the total number of tasks matching the filters across all pages. Default is 0.
        /// </summary>
        public int TotalSize { get; set; }
    }
}
