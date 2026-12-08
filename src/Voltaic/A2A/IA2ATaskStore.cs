namespace Voltaic.A2A
{
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Persists A2A tasks for <see cref="A2AHttpServer"/> and <see cref="A2AGrpcServer"/>. Implementations must be
    /// thread-safe, and should store and return copies so callers cannot mutate stored state.
    /// <see cref="InMemoryA2ATaskStore"/> is the default.
    /// </summary>
    public interface IA2ATaskStore
    {
        /// <summary>
        /// Gets a task by ID.
        /// </summary>
        /// <param name="taskId">The task ID.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The task, or null when no task has that ID.</returns>
        Task<AgentTask?> GetTaskAsync(string taskId, CancellationToken token = default);

        /// <summary>
        /// Creates or replaces a task.
        /// </summary>
        /// <param name="taskId">The task ID to store it under.</param>
        /// <param name="task">The task to store.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the task has been stored.</returns>
        Task SaveTaskAsync(string taskId, AgentTask task, CancellationToken token = default);

        /// <summary>
        /// Deletes a task. Deleting an unknown ID has no effect.
        /// </summary>
        /// <param name="taskId">The task ID.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the task has been deleted.</returns>
        Task DeleteTaskAsync(string taskId, CancellationToken token = default);

        /// <summary>
        /// Lists tasks, applying the request's filters (context ID, status, status timestamp), paging
        /// (page size and page token), history trimming, and artifact inclusion.
        /// </summary>
        /// <param name="request">The list request. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>One page of tasks, with the total count and the next page token (empty on the last page).</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the page token is invalid.</exception>
        Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, CancellationToken token = default);
    }
}
