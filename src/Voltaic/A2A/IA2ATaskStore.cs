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
    /// Persists A2A tasks for <see cref="A2AEndpoint"/>, <see cref="A2AHttpServer"/>, and <see cref="A2AGrpcServer"/>.
    /// Implementations must be thread-safe, and should store and return copies so callers cannot mutate stored state.
    /// <see cref="InMemoryA2ATaskStore"/> is the default.
    /// <para>
    /// The servers call only the methods that take an <see cref="A2ACallContext"/>. Their default implementations ignore it
    /// and call the method without one, so a store that implements only those shows every task to every caller. Override the
    /// methods with a context to keep callers apart: record who created a task, return null for a task the caller may not
    /// see, and leave it out of lists. The client then gets the same answer as for a task that does not exist. Show every
    /// task when <see cref="A2ACallContext.IsHost"/> is true.
    /// </para>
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

        /// <summary>
        /// Gets a task by ID for a caller. The default implementation ignores the caller.
        /// </summary>
        /// <param name="taskId">The task ID.</param>
        /// <param name="context">The call.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The task, or null when no task has that ID or the caller may not see it.</returns>
        Task<AgentTask?> GetTaskAsync(string taskId, A2ACallContext context, CancellationToken token)
        {
            return GetTaskAsync(taskId, token);
        }

        /// <summary>
        /// Creates or replaces a task for a caller. The first save of a task decides who owns it. Events saved after the
        /// request has ended carry the context of the request that started the work. The default implementation ignores the
        /// caller.
        /// </summary>
        /// <param name="taskId">The task ID to store it under.</param>
        /// <param name="task">The task to store.</param>
        /// <param name="context">The call.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the task has been stored.</returns>
        Task SaveTaskAsync(string taskId, AgentTask task, A2ACallContext context, CancellationToken token)
        {
            return SaveTaskAsync(taskId, task, token);
        }

        /// <summary>
        /// Deletes a task for a caller. Voltaic does not call this; it is here for hosts. Deleting an unknown ID, or a task
        /// the caller may not see, has no effect. The default implementation ignores the caller.
        /// </summary>
        /// <param name="taskId">The task ID.</param>
        /// <param name="context">The call.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the task has been deleted.</returns>
        Task DeleteTaskAsync(string taskId, A2ACallContext context, CancellationToken token)
        {
            return DeleteTaskAsync(taskId, token);
        }

        /// <summary>
        /// Lists the tasks a caller may see, with the same filters and paging as the method without a context. Counts and
        /// page tokens must not reveal other callers' tasks. The default implementation ignores the caller.
        /// </summary>
        /// <param name="request">The list request. Must not be null.</param>
        /// <param name="context">The call.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>One page of tasks, with the total count and the next page token (empty on the last page).</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the page token is invalid.</exception>
        Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, A2ACallContext context, CancellationToken token)
        {
            return ListTasksAsync(request, token);
        }

        /// <summary>
        /// Claims a message ID, so that a repeated message is recognized. Called only when
        /// <see cref="A2AEndpoint.DeduplicateMessages"/> is on. The check and the claim must be one atomic step, and a claim
        /// must be scoped like a task, so one caller cannot find out which IDs another has used. The default implementation
        /// grants every claim, which turns deduplication off.
        /// </summary>
        /// <param name="messageId">The client's message ID.</param>
        /// <param name="taskId">The ID of the task the message belongs to.</param>
        /// <param name="context">The call.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>Null when the message is new and the claim is granted; otherwise the ID of the task that the first copy of the message belongs to.</returns>
        Task<string?> ClaimMessageAsync(string messageId, string taskId, A2ACallContext context, CancellationToken token)
        {
            return Task.FromResult<string?>(null);
        }

        /// <summary>
        /// Gives up a claim because its message failed before anything was saved, so that the client can send it again. The
        /// default implementation does nothing.
        /// </summary>
        /// <param name="messageId">The client's message ID.</param>
        /// <param name="taskId">The task ID the claim was made with. A claim made with another task ID must be kept.</param>
        /// <param name="context">The call.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the claim is released.</returns>
        Task ReleaseMessageAsync(string messageId, string taskId, A2ACallContext context, CancellationToken token)
        {
            return Task.CompletedTask;
        }
    }
}
