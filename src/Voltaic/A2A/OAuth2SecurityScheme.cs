namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// An OAuth 2.0 security scheme. Instances are not thread-safe.
    /// </summary>
    public class OAuth2SecurityScheme
    {
        /// <summary>
        /// Gets or sets the OAuth flows the agent supports. Default is an instance with no flows set.
        /// </summary>
        public OAuthFlows Flows { get; set; } = new OAuthFlows();

        /// <summary>
        /// Gets or sets a description of the scheme. Null when not provided.
        /// </summary>
        public string? Description { get; set; }
    }
}
