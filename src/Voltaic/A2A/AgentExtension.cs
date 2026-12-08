namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// A protocol extension an agent supports. Instances are not thread-safe.
    /// </summary>
    public class AgentExtension
    {
        /// <summary>
        /// Gets or sets the URI that identifies the extension. Default is an empty string.
        /// </summary>
        public string Uri { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a description of how the agent uses the extension. Null when not provided.
        /// </summary>
        public string? Description { get; set; }

        /// <summary>
        /// Gets or sets whether clients must support the extension to interact with the agent. Null when not declared (not required).
        /// </summary>
        public bool? Required { get; set; }

        /// <summary>
        /// Gets or sets extension-specific configuration parameters. Null when none are provided.
        /// </summary>
        public Dictionary<string, object?>? Params { get; set; }
    }
}
