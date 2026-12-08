namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// An API key security scheme. Instances are not thread-safe.
    /// </summary>
    public class ApiKeySecurityScheme
    {
        /// <summary>
        /// Gets or sets the name of the header, query parameter, or cookie carrying the key. Default is an empty string.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets where the key is sent: <c>header</c>, <c>query</c>, or <c>cookie</c>. Default is an empty string.
        /// </summary>
        public string In { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a description of the scheme. Null when not provided.
        /// </summary>
        public string? Description { get; set; }
    }
}
