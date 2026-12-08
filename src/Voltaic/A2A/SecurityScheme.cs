namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A security scheme an agent accepts. Exactly one variant property should be set; <see cref="SchemeCase"/>
    /// reports which. Instances are not thread-safe.
    /// </summary>
    public class SecurityScheme
    {
        /// <summary>
        /// Gets or sets the API key scheme. Null when another variant is used.
        /// </summary>
        public ApiKeySecurityScheme? ApiKeySecurityScheme { get; set; }

        /// <summary>
        /// Gets or sets the HTTP authentication scheme (for example Bearer). Null when another variant is used.
        /// </summary>
        public HttpAuthSecurityScheme? HttpAuthSecurityScheme { get; set; }

        /// <summary>
        /// Gets or sets the OAuth 2.0 scheme, serialized as <c>oauth2SecurityScheme</c>. Null when another variant is used.
        /// </summary>
        [JsonPropertyName("oauth2SecurityScheme")]
        public OAuth2SecurityScheme? OAuth2SecurityScheme { get; set; }

        /// <summary>
        /// Gets or sets the OpenID Connect scheme. Null when another variant is used.
        /// </summary>
        public OpenIdConnectSecurityScheme? OpenIdConnectSecurityScheme { get; set; }

        /// <summary>
        /// Gets or sets the mutual TLS scheme. Null when another variant is used.
        /// </summary>
        public MutualTlsSecurityScheme? MtlsSecurityScheme { get; set; }

        /// <summary>
        /// Gets which variant is set, checked in declaration order; <see cref="SecuritySchemeCase.None"/> when none is.
        /// Not serialized.
        /// </summary>
        [JsonIgnore]
        public SecuritySchemeCase SchemeCase =>
            ApiKeySecurityScheme != null ? SecuritySchemeCase.ApiKey :
            HttpAuthSecurityScheme != null ? SecuritySchemeCase.HttpAuth :
            OAuth2SecurityScheme != null ? SecuritySchemeCase.OAuth2 :
            OpenIdConnectSecurityScheme != null ? SecuritySchemeCase.OpenIdConnect :
            MtlsSecurityScheme != null ? SecuritySchemeCase.Mtls :
            SecuritySchemeCase.None;
    }
}
