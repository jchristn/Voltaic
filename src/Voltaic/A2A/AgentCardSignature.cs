namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// A JSON Web Signature (RFC 7515) over an Agent Card, in flattened form. Instances are not thread-safe.
    /// </summary>
    [JsonConverter(typeof(AgentCardSignatureJsonConverter))]
    public class AgentCardSignature
    {
        /// <summary>
        /// Gets or sets the unprotected JWS header as JSON text, for example <c>{"kid":"key-1"}</c>. It is a JSON object in
        /// the card: reading a card stores the object's text here, and writing one parses this text. Empty text, and
        /// text that is not a JSON object, is left out of the card. Default is an empty string.
        /// </summary>
        public string Header { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the base64url-encoded protected JWS header. Default is an empty string.
        /// </summary>
        public string Protected { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the base64url-encoded signature. Default is an empty string.
        /// </summary>
        public string Signature { get; set; } = string.Empty;
    }
}
