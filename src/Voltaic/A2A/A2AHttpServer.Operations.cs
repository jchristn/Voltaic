namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    public sealed partial class A2AHttpServer
    {
        /// <summary>
        /// Handles <c>SendMessage</c>: resolves or creates the task, runs the agent handler, applies its events to
        /// the task store, and returns the first event as a task (refreshed from the store) or a message. With
        /// <c>configuration.returnImmediately</c> (and <paramref name="streaming"/> false) the task is saved as
        /// submitted and returned at once while the handler runs in the background. The request's message has its
        /// <c>taskId</c> and <c>contextId</c> filled in.
        /// </summary>
        /// <param name="request">The request. Must contain a message.</param>
        /// <param name="streaming">True when called for a streaming request; recorded on <see cref="A2ARequestContext.StreamingResponse"/>.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The response, carrying either a task or a message.</returns>
        /// <remarks>
        /// When <see cref="SendMessageConfiguration.PushNotificationConfig"/> is set, it is registered for the task before
        /// the handler runs, so every event of the task is delivered to that webhook.
        /// </remarks>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the request or message is missing or the push notification URL is not allowed, <see cref="A2AErrorCode.TaskNotFound"/> when the message references an unknown task, <see cref="A2AErrorCode.UnsupportedOperation"/> when the task is terminal, <see cref="A2AErrorCode.PushNotificationNotSupported"/> when a push notification configuration is supplied but the Agent Card does not advertise push notifications, <see cref="A2AErrorCode.InternalError"/> when no handler is registered, or <see cref="A2AErrorCode.InvalidAgentResponse"/> when the handler produces no events.</exception>
        public Task<SendMessageResponse> SendMessageAsync(SendMessageRequest request, bool streaming, CancellationToken token = default)
        {
            return _Endpoint.SendAsync(request, null, streaming, token);
        }

        /// <summary>
        /// Handles <c>SendStreamingMessage</c>: runs the agent handler and yields each event of the task as it is applied
        /// to the task store. The stream ends after the event that carries a terminal state, even when another caller
        /// caused it (for example by canceling the task) or the handler is still running, and otherwise when the handler
        /// returns. Interrupted states (input required, authentication required) do not end it.
        /// </summary>
        /// <remarks>
        /// On a running server the task outlives the request: when the caller stops reading or disconnects, the handler keeps
        /// running and its events are still saved, so the caller can return with <see cref="SubscribeToTaskAsync"/> or
        /// <see cref="GetTaskAsync"/>. Called in-process on a server that is not running, canceling
        /// <paramref name="token"/> cancels the handler. When the handler throws, the error ends the stream and the task is
        /// saved as failed.
        /// </remarks>
        /// <param name="request">The request. Must contain a message.</param>
        /// <param name="token">Cancellation token for the stream.</param>
        /// <returns>The task's events, in order.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/>, <see cref="A2AErrorCode.TaskNotFound"/>, <see cref="A2AErrorCode.UnsupportedOperation"/>, or <see cref="A2AErrorCode.InternalError"/> under the same conditions as <see cref="SendMessageAsync"/>, and with <see cref="A2AErrorCode.UnsupportedOperation"/> when the Agent Card declares <c>capabilities.streaming</c> false.</exception>
        public IAsyncEnumerable<StreamResponse> SendStreamingMessageAsync(SendMessageRequest request, CancellationToken token = default)
        {
            return _Endpoint.SendStreamingMessageAsync(request, null, token);
        }

        /// <summary>
        /// Handles <c>GetTask</c>: returns a stored task, with history trimmed to <c>historyLength</c> when set.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The task.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the ID is missing or <c>historyLength</c> is negative, or <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID.</exception>
        public Task<AgentTask> GetTaskAsync(GetTaskRequest request, CancellationToken token = default)
        {
            return _Endpoint.GetTaskAsync(request, null, token);
        }

        /// <summary>
        /// Handles <c>ListTasks</c> by delegating to the task store.
        /// </summary>
        /// <param name="request">The request. Null is treated as an empty request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>One page of tasks.</returns>
        /// <exception cref="A2AProtocolException">Thrown by the store, for example with <see cref="A2AErrorCode.InvalidParams"/> for an invalid page token.</exception>
        public Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, CancellationToken token = default)
        {
            return _Endpoint.ListTasksAsync(request, null, token);
        }

        /// <summary>
        /// Handles <c>CancelTask</c>: calls <see cref="IA2AAgentHandler.CancelAsync"/>, applies its events, and
        /// returns the updated task.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The task after cancellation.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the ID is missing, <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID, <see cref="A2AErrorCode.TaskNotCancelable"/> when the task is terminal, or <see cref="A2AErrorCode.InternalError"/> when no handler is registered.</exception>
        public Task<AgentTask> CancelTaskAsync(CancelTaskRequest request, CancellationToken token = default)
        {
            return _Endpoint.CancelTaskAsync(request, null, token);
        }

        /// <summary>
        /// Handles <c>SubscribeToTask</c>: yields the current task, then every later event for it. The subscription ends
        /// after the event that carries a terminal state (completed, failed, canceled, or rejected), when the caller stops
        /// enumerating, or when <paramref name="token"/> is canceled. No event is missed or repeated between the current
        /// task and the later events, and every subscriber of a task sees the same events in the same order.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the stream.</param>
        /// <returns>The current task followed by its later events.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the ID is missing, <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID, or <see cref="A2AErrorCode.UnsupportedOperation"/> when the task is terminal or the Agent Card declares <c>capabilities.streaming</c> false.</exception>
        public IAsyncEnumerable<StreamResponse> SubscribeToTaskAsync(SubscribeToTaskRequest request, CancellationToken token = default)
        {
            return _Endpoint.SubscribeToTaskAsync(request, null, token);
        }

        /// <summary>
        /// Handles <c>CreateTaskPushNotificationConfig</c>: stores a push notification configuration for a task,
        /// replacing any with the same configuration ID. The ID is the request's, the config's, or a new one.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The stored configuration.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when the Agent Card does not advertise push notifications, <see cref="A2AErrorCode.InvalidParams"/> when the task ID is missing or the webhook URL is missing or not allowed (see <see cref="PushNotificationUrlValidator"/>), or <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID.</exception>
        public Task<TaskPushNotificationConfig> CreateTaskPushNotificationConfigAsync(CreateTaskPushNotificationConfigRequest request, CancellationToken token = default)
        {
            return _Endpoint.CreateTaskPushNotificationConfigAsync(request, null, token);
        }

        /// <summary>
        /// Handles <c>GetTaskPushNotificationConfig</c>: returns one stored configuration.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The configuration.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when push notifications are not advertised, <see cref="A2AErrorCode.InvalidParams"/> when an ID is missing, or <see cref="A2AErrorCode.TaskNotFound"/> when the task does not exist or has no configuration with that ID (the A2A specification uses the not-found error for both).</exception>
        public Task<TaskPushNotificationConfig> GetTaskPushNotificationConfigAsync(GetTaskPushNotificationConfigRequest request, CancellationToken token = default)
        {
            return _Endpoint.GetTaskPushNotificationConfigAsync(request, null, token);
        }

        /// <summary>
        /// Handles <c>ListTaskPushNotificationConfig</c>: returns a task's configurations ordered by ID; empty when
        /// there are none.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The configurations.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when push notifications are not advertised, <see cref="A2AErrorCode.InvalidParams"/> when the task ID is missing, or <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID.</exception>
        public Task<ListTaskPushNotificationConfigResponse> ListTaskPushNotificationConfigAsync(ListTaskPushNotificationConfigRequest request, CancellationToken token = default)
        {
            return _Endpoint.ListTaskPushNotificationConfigAsync(request, null, token);
        }

        /// <summary>
        /// Handles <c>DeleteTaskPushNotificationConfig</c>: removes a configuration so no further notifications are sent
        /// to it. Removing an unknown configuration of an existing task has no effect (the operation is idempotent).
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when push notifications are not advertised, <see cref="A2AErrorCode.InvalidParams"/> when the task ID is missing, or <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID.</exception>
        public Task DeleteTaskPushNotificationConfigAsync(DeleteTaskPushNotificationConfigRequest request, CancellationToken token = default)
        {
            return _Endpoint.DeleteTaskPushNotificationConfigAsync(request, null, token);
        }
    }
}
