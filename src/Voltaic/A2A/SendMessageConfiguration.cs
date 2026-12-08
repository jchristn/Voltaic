namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Options that control how <c>SendMessage</c> is processed. Instances are not thread-safe.
    /// </summary>
    public class SendMessageConfiguration
    {
        /// <summary>
        /// Gets or sets the output media types the client accepts. Null accepts any.
        /// </summary>
        public List<string>? AcceptedOutputModes { get; set; }

        /// <summary>
        /// Gets or sets a push notification configuration to register for the resulting task. Null registers none.
        /// Serialized as <c>taskPushNotificationConfig</c>, the A2A v1.0 name; the older name
        /// <c>pushNotificationConfig</c> is also accepted when reading.
        /// </summary>
        [JsonPropertyName("taskPushNotificationConfig")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PushNotificationConfig? PushNotificationConfig { get; set; }

        [JsonInclude]
        [JsonPropertyName("pushNotificationConfig")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        internal PushNotificationConfig? LegacyPushNotificationConfig
        {
            get => null;
            set
            {
                if (value != null && PushNotificationConfig == null) PushNotificationConfig = value;
            }
        }

        /// <summary>
        /// Gets or sets the maximum number of history messages to include in the returned task. Null includes the
        /// full history; zero includes none.
        /// </summary>
        public int? HistoryLength { get; set; }

        /// <summary>
        /// Gets or sets whether the server returns as soon as the task is created (true) instead of waiting for it to
        /// reach a terminal or interrupted state (false). Default is false.
        /// </summary>
        public bool ReturnImmediately { get; set; }
    }
}
