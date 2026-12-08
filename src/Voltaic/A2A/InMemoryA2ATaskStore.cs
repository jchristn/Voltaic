namespace Voltaic.A2A
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An in-memory, thread-safe <see cref="IA2ATaskStore"/>. Tasks are cloned on save and on read, so callers
    /// never share state with the store. Contents are lost when the process exits.
    /// </summary>
    public sealed class InMemoryA2ATaskStore : IA2ATaskStore
    {
        private readonly ConcurrentDictionary<string, AgentTask> _Tasks = new ConcurrentDictionary<string, AgentTask>(StringComparer.Ordinal);

        /// <summary>
        /// Gets a copy of a task by ID.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A copy of the task, or null when no task has that ID.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="taskId"/> is null.</exception>
        public Task<AgentTask?> GetTaskAsync(string taskId, CancellationToken token = default)
        {
            if (_Tasks.TryGetValue(taskId, out AgentTask? task))
            {
                return Task.FromResult<AgentTask?>(task.Clone());
            }

            return Task.FromResult<AgentTask?>(null);
        }

        /// <summary>
        /// Stores a copy of a task, replacing any task with the same ID.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="task">The task. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="taskId"/> or <paramref name="task"/> is null.</exception>
        public Task SaveTaskAsync(string taskId, AgentTask task, CancellationToken token = default)
        {
            if (taskId == null) throw new ArgumentNullException(nameof(taskId));
            if (task == null) throw new ArgumentNullException(nameof(task));
            _Tasks[taskId] = task.Clone();
            return Task.CompletedTask;
        }

        /// <summary>
        /// Deletes a task. Deleting an unknown ID has no effect.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="taskId"/> is null.</exception>
        public Task DeleteTaskAsync(string taskId, CancellationToken token = default)
        {
            _Tasks.TryRemove(taskId, out _);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Lists copies of the stored tasks, ordered by task ID (ordinal). Filters by context ID, status, and
        /// status timestamp when set. The page size defaults to 100 and is at least 1; the page token is the
        /// zero-based offset of the first task on the page. History is trimmed to
        /// <see cref="ListTasksRequest.HistoryLength"/>, and artifacts are removed when
        /// <see cref="ListTasksRequest.IncludeArtifacts"/> is false.
        /// </summary>
        /// <param name="request">The list request. Null is treated as an empty request (no filters, first page).</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>One page of tasks, with the total count and the next page token (empty on the last page).</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the page token is not a non-negative integer.</exception>
        public Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, CancellationToken token = default)
        {
            request ??= new ListTasksRequest();
            IEnumerable<AgentTask> query = _Tasks.Values.Select(task => task.Clone());
            if (!String.IsNullOrEmpty(request.ContextId))
            {
                query = query.Where(task => StringComparer.Ordinal.Equals(task.ContextId, request.ContextId));
            }

            if (request.Status != null)
            {
                query = query.Where(task => task.Status.State == request.Status.Value);
            }

            if (request.StatusTimestampAfter != null)
            {
                query = query.Where(task => task.Status.Timestamp != null && task.Status.Timestamp > request.StatusTimestampAfter);
            }

            List<AgentTask> all = query.OrderBy(task => task.Id, StringComparer.Ordinal).ToList();
            int offset = 0;
            if (!String.IsNullOrEmpty(request.PageToken) && (!Int32.TryParse(request.PageToken, out offset) || offset < 0))
            {
                throw A2AProtocolException.InvalidParams($"Invalid pageToken '{request.PageToken}'.");
            }

            int pageSize = Math.Max(1, request.PageSize ?? 100);
            List<AgentTask> page = all.Skip(offset).Take(pageSize).Select(task =>
            {
                AgentTask trimmed = task.WithHistoryTrimmedTo(request.HistoryLength);
                if (request.IncludeArtifacts == false)
                {
                    trimmed.Artifacts = null;
                }

                return trimmed;
            }).ToList();

            int nextOffset = offset + page.Count;
            return Task.FromResult(new ListTasksResponse
            {
                Tasks = page,
                PageSize = page.Count,
                TotalSize = all.Count,
                NextPageToken = nextOffset < all.Count ? nextOffset.ToString() : string.Empty
            });
        }
    }
}
