namespace Test.Shared
{
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.A2A;

    /// <summary>
    /// An in-memory task store whose reads and writes take a while, as a database's would.
    /// </summary>
    internal sealed class SlowTaskStore : IA2ATaskStore
    {
        private readonly InMemoryA2ATaskStore _Inner = new InMemoryA2ATaskStore();
        private readonly int _DelayMs;

        public SlowTaskStore(int delayMs)
        {
            _DelayMs = delayMs;
        }

        public async Task<AgentTask?> GetTaskAsync(string taskId, CancellationToken token = default)
        {
            await Task.Delay(_DelayMs, token).ConfigureAwait(false);
            return await _Inner.GetTaskAsync(taskId, token).ConfigureAwait(false);
        }

        public async Task SaveTaskAsync(string taskId, AgentTask task, CancellationToken token = default)
        {
            await Task.Delay(_DelayMs, token).ConfigureAwait(false);
            await _Inner.SaveTaskAsync(taskId, task, token).ConfigureAwait(false);
        }

        public Task DeleteTaskAsync(string taskId, CancellationToken token = default)
        {
            return _Inner.DeleteTaskAsync(taskId, token);
        }

        public Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, CancellationToken token = default)
        {
            return _Inner.ListTasksAsync(request, token);
        }
    }
}
