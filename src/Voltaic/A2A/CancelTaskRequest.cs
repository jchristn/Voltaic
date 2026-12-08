namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Parameters of <c>CancelTask</c>. Instances are not thread-safe.
    /// </summary>
    public class CancelTaskRequest
    {
        /// <summary>
        /// Gets or sets the tenant the request targets. Null for single-tenant agents.
        /// </summary>
        public string? Tenant { get; set; }

        /// <summary>
        /// Gets or sets the identifier of the task to cancel. Default is an empty string.
        /// </summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets optional request metadata. Null when none.
        /// </summary>
        public Dictionary<string, object?>? Metadata { get; set; }
    }
}
