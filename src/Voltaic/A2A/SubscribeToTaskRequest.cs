namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Parameters of <c>SubscribeToTask</c>, which streams updates for an existing task. Instances are not thread-safe.
    /// </summary>
    public class SubscribeToTaskRequest
    {
        /// <summary>
        /// Gets or sets the tenant the request targets. Null for single-tenant agents.
        /// </summary>
        public string? Tenant { get; set; }

        /// <summary>
        /// Gets or sets the identifier of the task to subscribe to. Default is an empty string.
        /// </summary>
        public string Id { get; set; } = string.Empty;
    }
}
