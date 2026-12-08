namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Parameters of <c>GetExtendedAgentCard</c>, which returns the authenticated extended Agent Card.
    /// Instances are not thread-safe.
    /// </summary>
    public class GetExtendedAgentCardRequest
    {
        /// <summary>
        /// Gets or sets the tenant the request targets. Null for single-tenant agents.
        /// </summary>
        public string? Tenant { get; set; }
    }
}
