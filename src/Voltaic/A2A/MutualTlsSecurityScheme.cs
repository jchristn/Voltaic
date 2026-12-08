namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// A mutual TLS security scheme: clients authenticate with a TLS client certificate. Instances are not thread-safe.
    /// </summary>
    public class MutualTlsSecurityScheme
    {
        /// <summary>
        /// Gets or sets a description of the scheme. Null when not provided.
        /// </summary>
        public string? Description { get; set; }
    }
}
