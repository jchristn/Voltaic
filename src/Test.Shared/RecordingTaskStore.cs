namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.A2A;

    /// <summary>
    /// A task store that records the context of each call, and refuses calls without one.
    /// </summary>
    internal sealed class RecordingTaskStore : IA2ATaskStore
    {
        private readonly InMemoryA2ATaskStore _Inner = new InMemoryA2ATaskStore();

        public ConcurrentQueue<A2ACallContext> Contexts { get; } = new ConcurrentQueue<A2ACallContext>();

        public Task<AgentTask?> GetTaskAsync(string taskId, CancellationToken token = default) => throw new InvalidOperationException("No context.");

        public Task SaveTaskAsync(string taskId, AgentTask task, CancellationToken token = default) => throw new InvalidOperationException("No context.");

        public Task DeleteTaskAsync(string taskId, CancellationToken token = default) => throw new InvalidOperationException("No context.");

        public Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, CancellationToken token = default) => throw new InvalidOperationException("No context.");

        public Task<AgentTask?> GetTaskAsync(string taskId, A2ACallContext context, CancellationToken token)
        {
            Contexts.Enqueue(context);
            return _Inner.GetTaskAsync(taskId, context, token);
        }

        public Task SaveTaskAsync(string taskId, AgentTask task, A2ACallContext context, CancellationToken token)
        {
            Contexts.Enqueue(context);
            return _Inner.SaveTaskAsync(taskId, task, context, token);
        }

        public Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, A2ACallContext context, CancellationToken token)
        {
            Contexts.Enqueue(context);
            return _Inner.ListTasksAsync(request, context, token);
        }
    }
}
