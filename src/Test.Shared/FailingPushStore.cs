namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.A2A;

    /// <summary>
    /// A push notification store whose database is down.
    /// </summary>
    internal sealed class FailingPushStore : IA2APushConfigStore
    {
        public Task SaveAsync(TaskPushNotificationConfig config, A2ACallContext context, CancellationToken token = default) => throw new InvalidOperationException("Down.");

        public Task<TaskPushNotificationConfig?> GetAsync(string taskId, string configId, A2ACallContext context, CancellationToken token = default) => throw new InvalidOperationException("Down.");

        public Task<IReadOnlyList<TaskPushNotificationConfig>> ListAsync(string taskId, A2ACallContext context, CancellationToken token = default) => throw new InvalidOperationException("Down.");

        public Task DeleteAsync(string taskId, string configId, A2ACallContext context, CancellationToken token = default) => throw new InvalidOperationException("Down.");
    }
}
