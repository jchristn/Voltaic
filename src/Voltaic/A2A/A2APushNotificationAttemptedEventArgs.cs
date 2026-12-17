namespace Voltaic.A2A
{
    using System;

    /// <summary>
    /// Reports how one attempt to deliver a push notification went. It carries no URL, credentials, or payload.
    /// </summary>
    public sealed class A2APushNotificationAttemptedEventArgs : EventArgs
    {
        /// <summary>
        /// Gets the delivery's ID, the same for every attempt.
        /// </summary>
        public string DeliveryId { get; init; } = String.Empty;

        /// <summary>
        /// Gets the ID of the agent the task belongs to. An empty string on servers with one agent.
        /// </summary>
        public string AgentId { get; init; } = String.Empty;

        /// <summary>
        /// Gets the task ID.
        /// </summary>
        public string TaskId { get; init; } = String.Empty;

        /// <summary>
        /// Gets the push notification configuration ID.
        /// </summary>
        public string ConfigurationId { get; init; } = String.Empty;

        /// <summary>
        /// Gets the attempt number, starting at 1.
        /// </summary>
        public int Attempt { get; init; }

        /// <summary>
        /// Gets how long the attempt took, including the request hook.
        /// </summary>
        public TimeSpan Duration { get; init; }

        /// <summary>
        /// Gets whether the webhook accepted the notification with a 2xx status.
        /// </summary>
        public bool Succeeded { get; init; }

        /// <summary>
        /// Gets the HTTP status the webhook answered with, or null when there was no answer.
        /// </summary>
        public int? StatusCode { get; init; }

        /// <summary>
        /// Gets what went wrong: <c>http_error</c> (a status outside 2xx), <c>timeout</c>, <c>address_refused</c> (the address
        /// policy), <c>connection</c>, <c>hook</c> (the request hook threw), or <c>canceled</c> (the server shut down). Null on
        /// success.
        /// </summary>
        public string? Error { get; init; }

        /// <summary>
        /// Gets whether another attempt follows. When false, this delivery is finished, successfully or not.
        /// </summary>
        public bool WillRetry { get; init; }
    }
}
