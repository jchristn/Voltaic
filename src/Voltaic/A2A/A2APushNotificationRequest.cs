namespace Voltaic.A2A
{
    using System;
    using System.Net.Http.Headers;

    /// <summary>
    /// One push notification about to be sent, passed to <see cref="A2AEndpoint.PushNotificationRequestHook"/> so that the
    /// application can sign it. Valid only while the hook runs. Not thread-safe.
    /// </summary>
    public sealed class A2APushNotificationRequest
    {
        internal A2APushNotificationRequest(string deliveryId, int attempt, string agentId, TaskPushNotificationConfig configuration, Uri url, ReadOnlyMemory<byte> body, HttpRequestHeaders headers)
        {
            DeliveryId = deliveryId;
            Attempt = attempt;
            AgentId = agentId;
            Configuration = configuration;
            Url = url;
            Body = body;
            Headers = headers;
        }

        /// <summary>
        /// Gets the delivery's ID, also sent as the <see cref="A2AProtocol.NotificationIdHeader"/> header. It is the same for
        /// every attempt, so a receiver can drop duplicates.
        /// </summary>
        public string DeliveryId { get; }

        /// <summary>
        /// Gets the attempt number, starting at 1.
        /// </summary>
        public int Attempt { get; }

        /// <summary>
        /// Gets the ID of the agent the task belongs to. An empty string on servers with one agent.
        /// </summary>
        public string AgentId { get; }

        /// <summary>
        /// Gets the configuration the notification is sent for. It carries the webhook's credentials, so do not log it.
        /// </summary>
        public TaskPushNotificationConfig Configuration { get; }

        /// <summary>
        /// Gets the webhook URL.
        /// </summary>
        public Uri Url { get; }

        /// <summary>
        /// Gets the exact bytes of the request body.
        /// </summary>
        public ReadOnlyMemory<byte> Body { get; }

        /// <summary>
        /// Gets the request headers, with Voltaic's own already set. Add headers here, for example a signature;
        /// <see cref="HttpHeaders.TryAddWithoutValidation(string, string)"/> accepts any name.
        /// </summary>
        public HttpRequestHeaders Headers { get; }
    }
}
