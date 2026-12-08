namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// The OAuth 2.0 flows an <see cref="OAuth2SecurityScheme"/> supports. Unset flows are null.
    /// Instances are not thread-safe.
    /// </summary>
    public class OAuthFlows
    {
        /// <summary>
        /// Gets or sets the authorization code flow. Null when not supported.
        /// </summary>
        public OAuthFlow? AuthorizationCode { get; set; }

        /// <summary>
        /// Gets or sets the client credentials flow. Null when not supported.
        /// </summary>
        public OAuthFlow? ClientCredentials { get; set; }

        /// <summary>
        /// Gets or sets the device authorization flow (RFC 8628). Null when not supported.
        /// </summary>
        public OAuthFlow? DeviceCode { get; set; }

        /// <summary>
        /// Gets or sets the implicit flow (deprecated in OAuth 2.1). Null when not supported.
        /// </summary>
        public OAuthFlow? Implicit { get; set; }

        /// <summary>
        /// Gets or sets the resource owner password flow (deprecated in OAuth 2.1). Null when not supported.
        /// </summary>
        public OAuthFlow? Password { get; set; }
    }
}
