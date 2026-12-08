namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// The result of <c>ListTaskPushNotificationConfig</c>. Instances are not thread-safe.
    /// </summary>
    public class ListTaskPushNotificationConfigResponse
    {
        /// <summary>
        /// Gets or sets the task's push notification configurations. Default is an empty list.
        /// </summary>
        public List<TaskPushNotificationConfig> Configs { get; set; } = new List<TaskPushNotificationConfig>();
    }
}
