namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Identifies which variant a <see cref="SecurityScheme"/> carries.
    /// </summary>
    public enum SecuritySchemeCase
    {
        /// <summary>
        /// No variant is set.
        /// </summary>
        None,

        /// <summary>
        /// <see cref="SecurityScheme.ApiKeySecurityScheme"/> is set.
        /// </summary>
        ApiKey,

        /// <summary>
        /// <see cref="SecurityScheme.HttpAuthSecurityScheme"/> is set.
        /// </summary>
        HttpAuth,

        /// <summary>
        /// <see cref="SecurityScheme.OAuth2SecurityScheme"/> is set.
        /// </summary>
        OAuth2,

        /// <summary>
        /// <see cref="SecurityScheme.OpenIdConnectSecurityScheme"/> is set.
        /// </summary>
        OpenIdConnect,

        /// <summary>
        /// <see cref="SecurityScheme.MtlsSecurityScheme"/> is set.
        /// </summary>
        Mtls
    }
}
