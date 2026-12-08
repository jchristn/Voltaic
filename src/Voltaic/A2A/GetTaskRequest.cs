namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Parameters of <c>GetTask</c>. Instances are not thread-safe.
    /// </summary>
    public class GetTaskRequest
    {
        /// <summary>
        /// Gets or sets the tenant the request targets. Null for single-tenant agents.
        /// </summary>
        public string? Tenant { get; set; }

        /// <summary>
        /// Gets or sets the identifier of the task to retrieve. Default is an empty string.
        /// </summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the maximum number of history messages to include. Null includes the full history.
        /// </summary>
        public int? HistoryLength { get; set; }
    }
}
