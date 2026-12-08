namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Parameters of <c>CreateTaskPushNotificationConfig</c>. Instances are not thread-safe.
    /// </summary>
    [JsonConverter(typeof(CreateTaskPushNotificationConfigRequestJsonConverter))]
    public class CreateTaskPushNotificationConfigRequest
    {
        /// <summary>
        /// Gets or sets the tenant the request targets. Null for single-tenant agents.
        /// </summary>
        public string? Tenant { get; set; }

        /// <summary>
        /// Gets or sets the task to register the configuration for. Default is an empty string.
        /// </summary>
        public string TaskId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the identifier to give the configuration. Default is an empty string.
        /// </summary>
        public string ConfigId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the configuration to register. Default is an empty configuration.
        /// </summary>
        public PushNotificationConfig Config { get; set; } = new PushNotificationConfig();
    }
}
