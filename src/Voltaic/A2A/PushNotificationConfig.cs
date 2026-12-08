namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Where and how an agent delivers push notifications for a task. Instances are not thread-safe.
    /// </summary>
    public class PushNotificationConfig
    {
        /// <summary>
        /// Gets or sets the configuration identifier. Null lets the server assign one.
        /// </summary>
        public string? Id { get; set; }

        /// <summary>
        /// Gets or sets the client endpoint URL the agent posts notifications to. Default is an empty string.
        /// </summary>
        public string Url { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the credentials the agent uses when calling <see cref="Url"/>. Null when none are needed.
        /// </summary>
        public AuthenticationInfo? Authentication { get; set; }

        /// <summary>
        /// Gets or sets an opaque token the agent includes with each notification so the receiver can validate it.
        /// Null when not used.
        /// </summary>
        public string? Token { get; set; }
    }
}
