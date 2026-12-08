namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// An HTTP authentication security scheme (RFC 7235), such as Bearer or Basic. Instances are not thread-safe.
    /// </summary>
    public class HttpAuthSecurityScheme
    {
        /// <summary>
        /// Gets or sets the HTTP authentication scheme name, for example <c>Bearer</c>. Default is an empty string.
        /// </summary>
        public string Scheme { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a hint about the bearer token format, for example <c>JWT</c>. Null when not provided.
        /// </summary>
        public string? BearerFormat { get; set; }

        /// <summary>
        /// Gets or sets a description of the scheme. Null when not provided.
        /// </summary>
        public string? Description { get; set; }
    }
}
