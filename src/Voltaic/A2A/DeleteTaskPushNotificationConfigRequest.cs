namespace Voltaic.A2A
{
    using System;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Parameters of <c>DeleteTaskPushNotificationConfig</c>. Instances are not thread-safe.
    /// </summary>
    public class DeleteTaskPushNotificationConfigRequest
    {
        /// <summary>
        /// Gets or sets the tenant the request targets. Null for single-tenant agents.
        /// </summary>
        public string? Tenant { get; set; }

        /// <summary>
        /// Gets or sets the task the configuration belongs to. Default is an empty string.
        /// </summary>
        public string TaskId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the identifier of the configuration to delete. Default is an empty string.
        /// Serialized as <c>id</c>, the A2A v1.0 name; the older <c>configId</c> is also accepted when reading.
        /// </summary>
        [JsonPropertyName("id")]
        public string ConfigId { get; set; } = string.Empty;

        [JsonInclude]
        [JsonPropertyName("configId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        internal string? LegacyConfigId
        {
            get => null;
            set
            {
                if (!String.IsNullOrEmpty(value) && String.IsNullOrEmpty(ConfigId)) ConfigId = value;
            }
        }
    }
}
