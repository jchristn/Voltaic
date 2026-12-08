namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// The organization that provides an agent. Instances are not thread-safe.
    /// </summary>
    public class AgentProvider
    {
        /// <summary>
        /// Gets or sets the provider's organization name. Default is an empty string.
        /// </summary>
        public string Organization { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the provider's website URL. Null when not provided.
        /// </summary>
        public string? Url { get; set; }
    }
}
