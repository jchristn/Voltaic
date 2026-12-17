namespace Test.Shared
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.A2A;

    /// <summary>
    /// A push notification store whose reads take long and short times in turn, which would reorder events if reads overlapped.
    /// </summary>
    internal sealed class UnevenPushStore : IA2APushConfigStore
    {
        private readonly InMemoryA2APushConfigStore _Inner = new InMemoryA2APushConfigStore();
        private int _Reads;

        public Task SaveAsync(TaskPushNotificationConfig config, A2ACallContext context, CancellationToken token = default) => _Inner.SaveAsync(config, context, token);

        public Task<TaskPushNotificationConfig?> GetAsync(string taskId, string configId, A2ACallContext context, CancellationToken token = default) => _Inner.GetAsync(taskId, configId, context, token);

        public async Task<IReadOnlyList<TaskPushNotificationConfig>> ListAsync(string taskId, A2ACallContext context, CancellationToken token = default)
        {
            await Task.Delay(Interlocked.Increment(ref _Reads) % 2 == 0 ? 1 : 30, token).ConfigureAwait(false);
            return await _Inner.ListAsync(taskId, context, token).ConfigureAwait(false);
        }

        public Task DeleteAsync(string taskId, string configId, A2ACallContext context, CancellationToken token = default) => _Inner.DeleteAsync(taskId, configId, context, token);
    }
}
