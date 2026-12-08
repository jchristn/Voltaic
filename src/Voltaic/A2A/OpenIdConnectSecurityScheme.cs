namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// An OpenID Connect security scheme. Instances are not thread-safe.
    /// </summary>
    public class OpenIdConnectSecurityScheme
    {
        /// <summary>
        /// Gets or sets the OpenID Connect discovery URL. Default is an empty string.
        /// </summary>
        public string OpenIdConnectUrl { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a description of the scheme. Null when not provided.
        /// </summary>
        public string? Description { get; set; }
    }
}
