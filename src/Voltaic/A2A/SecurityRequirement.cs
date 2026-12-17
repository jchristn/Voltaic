namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// One acceptable combination of security schemes: a request satisfies it by meeting every listed scheme.
    /// Instances are not thread-safe.
    /// </summary>
    [JsonConverter(typeof(SecurityRequirementJsonConverter))]
    public class SecurityRequirement
    {
        /// <summary>
        /// Gets or sets the required schemes, mapping each scheme name (a key of <see cref="AgentCard.SecuritySchemes"/>)
        /// to the scopes it requires (empty when the scheme has no scopes). Null when no schemes are listed.
        /// </summary>
        public Dictionary<string, List<string>>? Schemes { get; set; }
    }
}
