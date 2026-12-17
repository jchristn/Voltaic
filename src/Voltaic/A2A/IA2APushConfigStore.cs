namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Keeps the push notification configurations of tasks. Use your own to let webhooks survive a restart.
    /// Implementations must be thread-safe. <see cref="InMemoryA2APushConfigStore"/> is the default.
    /// <para>
    /// Security: stored entries contain credentials for the client's webhook (<see cref="PushNotificationConfig.Token"/> and
    /// <see cref="AuthenticationInfo.Credentials"/>). Encrypt them at rest and keep them out of logs.
    /// </para>
    /// <para>
    /// The endpoint checks that the caller may see the task before it calls the store, so a store does not have to check the
    /// principal again. It must keep agents apart (<see cref="A2ACallContext.AgentId"/>).
    /// </para>
    /// </summary>
    public interface IA2APushConfigStore
    {
        /// <summary>
        /// Creates or replaces a configuration. Its task ID and ID are set.
        /// </summary>
        /// <param name="config">The configuration. Must not be null.</param>
        /// <param name="context">The call.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the configuration is stored.</returns>
        Task SaveAsync(TaskPushNotificationConfig config, A2ACallContext context, CancellationToken token = default);

        /// <summary>
        /// Gets one configuration of a task.
        /// </summary>
        /// <param name="taskId">The task ID.</param>
        /// <param name="configId">The configuration ID.</param>
        /// <param name="context">The call.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The configuration, or null when there is none.</returns>
        Task<TaskPushNotificationConfig?> GetAsync(string taskId, string configId, A2ACallContext context, CancellationToken token = default);

        /// <summary>
        /// Lists a task's configurations. It is called for every event of a task whose agent advertises push notifications,
        /// and the next event of that task waits for it, so it should be fast. An exception here is logged and the event is not
        /// delivered to webhooks; the task is not affected.
        /// </summary>
        /// <param name="taskId">The task ID.</param>
        /// <param name="context">The call. For an event, the one that started the work.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The configurations, in any order; empty when there are none.</returns>
        Task<IReadOnlyList<TaskPushNotificationConfig>> ListAsync(string taskId, A2ACallContext context, CancellationToken token = default);

        /// <summary>
        /// Deletes a configuration. Deleting one that does not exist has no effect.
        /// </summary>
        /// <param name="taskId">The task ID.</param>
        /// <param name="configId">The configuration ID.</param>
        /// <param name="context">The call.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the configuration is deleted.</returns>
        Task DeleteAsync(string taskId, string configId, A2ACallContext context, CancellationToken token = default);
    }
}
