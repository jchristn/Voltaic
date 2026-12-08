namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A push notification configuration registered for a specific task. Instances are not thread-safe.
    /// </summary>
    [JsonConverter(typeof(TaskPushNotificationConfigJsonConverter))]
    public class TaskPushNotificationConfig
    {
        /// <summary>
        /// Gets or sets the configuration identifier. Default is an empty string.
        /// </summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the task the configuration belongs to. Default is an empty string.
        /// </summary>
        public string TaskId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the notification endpoint and credentials. Default is an empty configuration.
        /// </summary>
        public PushNotificationConfig PushNotificationConfig { get; set; } = new PushNotificationConfig();

        /// <summary>
        /// Gets or sets the tenant the configuration belongs to. Null for single-tenant agents.
        /// </summary>
        public string? Tenant { get; set; }
    }
}
