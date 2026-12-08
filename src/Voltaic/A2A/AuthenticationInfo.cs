namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Credentials the agent presents when it calls a push notification endpoint. Instances are not thread-safe.
    /// </summary>
    public class AuthenticationInfo
    {
        /// <summary>
        /// Gets or sets the authentication scheme, for example <c>Bearer</c>. Default is an empty string.
        /// </summary>
        public string Scheme { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the credentials for <see cref="Scheme"/>. Null when the scheme needs none or they are
        /// obtained out of band. Treat as a secret.
        /// </summary>
        public string? Credentials { get; set; }
    }
}
