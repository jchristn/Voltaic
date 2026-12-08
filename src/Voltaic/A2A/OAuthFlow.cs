namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// The endpoints and scopes of one OAuth 2.0 flow. Which URLs apply depends on the flow. Instances are not thread-safe.
    /// </summary>
    public class OAuthFlow
    {
        /// <summary>
        /// Gets or sets the authorization endpoint URL (authorization code and implicit flows). Null when not applicable.
        /// </summary>
        public string? AuthorizationUrl { get; set; }

        /// <summary>
        /// Gets or sets the token endpoint URL. Null when not applicable (implicit flow).
        /// </summary>
        public string? TokenUrl { get; set; }

        /// <summary>
        /// Gets or sets the refresh token endpoint URL. Null when not provided.
        /// </summary>
        public string? RefreshUrl { get; set; }

        /// <summary>
        /// Gets or sets the available scopes, mapping each scope name to its description. Default is an empty dictionary.
        /// </summary>
        public Dictionary<string, string> Scopes { get; set; } = new Dictionary<string, string>();
    }
}
