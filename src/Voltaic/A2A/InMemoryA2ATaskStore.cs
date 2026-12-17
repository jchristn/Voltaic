namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An in-memory, thread-safe <see cref="IA2ATaskStore"/>. Tasks are cloned on save and on read, so callers
    /// never share state with the store. Contents are lost when the process exits.
    /// <para>
    /// Tasks belong to the agent, tenant, and principal that created them, and nobody else can see them (see
    /// <see cref="ScopeToPrincipal"/>). The methods without an <see cref="A2ACallContext"/> are for the hosting application:
    /// they see every task. A task the host saves that way belongs to no principal and no tenant, so only callers without
    /// either can see it.
    /// </para>
    /// </summary>
    public sealed class InMemoryA2ATaskStore : IA2ATaskStore
    {
        private readonly object _Lock = new object();
        private readonly Dictionary<string, List<A2AStoredTask>> _Tasks = new Dictionary<string, List<A2AStoredTask>>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _Claims = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Queue<string> _ClaimOrder = new Queue<string>();
        private int _MaxMessageClaims = 100000;

        /// <summary>
        /// Gets or sets whether a task is visible only to the principal that created it
        /// (<see cref="Core.AuthenticationResult.Principal"/>). Default is true. Without authentication every caller has the
        /// same (missing) principal, so nothing changes there. Set it to false when your principals share tasks; agents and
        /// tenants are still kept apart.
        /// </summary>
        public bool ScopeToPrincipal { get; set; } = true;

        /// <summary>
        /// Gets or sets how many message IDs are remembered for <see cref="A2AEndpoint.DeduplicateMessages"/>. The oldest are
        /// forgotten first. Default is 100000. Minimum is 1.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 1.</exception>
        public int MaxMessageClaims
        {
            get => _MaxMessageClaims;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(value), "The store must remember at least one message ID.");
                _MaxMessageClaims = value;
            }
        }

        /// <summary>
        /// Gets a copy of a task by ID, whoever owns it.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A copy of the task, or null when no task has that ID.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="taskId"/> is null.</exception>
        public Task<AgentTask?> GetTaskAsync(string taskId, CancellationToken token = default)
        {
            return Task.FromResult(Get(taskId, null));
        }

        /// <summary>
        /// Gets a copy of a task the caller may see.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="context">The call. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A copy of the task, or null when there is none or it belongs to someone else.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="taskId"/> or <paramref name="context"/> is null.</exception>
        public Task<AgentTask?> GetTaskAsync(string taskId, A2ACallContext context, CancellationToken token)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return Task.FromResult(Get(taskId, context));
        }

        /// <summary>
        /// Stores a copy of a task, replacing any task with the same ID and keeping its owner.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="task">The task. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="taskId"/> or <paramref name="task"/> is null.</exception>
        public Task SaveTaskAsync(string taskId, AgentTask task, CancellationToken token = default)
        {
            Save(taskId, task, null);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Stores a copy of a task. A task the caller may see is replaced and keeps its owner; otherwise a new one is created
        /// that belongs to the caller.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="task">The task. Must not be null.</param>
        /// <param name="context">The call. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="taskId"/>, <paramref name="task"/>, or <paramref name="context"/> is null.</exception>
        public Task SaveTaskAsync(string taskId, AgentTask task, A2ACallContext context, CancellationToken token)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            Save(taskId, task, context);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Deletes a task, whoever owns it. Deleting an unknown ID has no effect.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="taskId"/> is null.</exception>
        public Task DeleteTaskAsync(string taskId, CancellationToken token = default)
        {
            Delete(taskId, null);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Deletes a task the caller may see. Otherwise nothing happens.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="context">The call. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="taskId"/> or <paramref name="context"/> is null.</exception>
        public Task DeleteTaskAsync(string taskId, A2ACallContext context, CancellationToken token)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            Delete(taskId, context);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Lists copies of every stored task, ordered by task ID (ordinal). Filters by context ID, status, and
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
            return Task.FromResult(List(request, null));
        }

        /// <summary>
        /// Lists copies of the tasks the caller may see, with the same order, filters, and paging as
        /// <see cref="ListTasksAsync(ListTasksRequest, CancellationToken)"/>.
        /// </summary>
        /// <param name="request">The list request. Null is treated as an empty request (no filters, first page).</param>
        /// <param name="context">The call. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>One page of tasks, with the number of tasks the caller may see and the next page token (empty on the last page).</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the page token is not a non-negative integer.</exception>
        public Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, A2ACallContext context, CancellationToken token)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return Task.FromResult(List(request, context));
        }

        /// <summary>
        /// Claims a message ID for the caller's agent, tenant, and (with <see cref="ScopeToPrincipal"/>) principal.
        /// </summary>
        /// <param name="messageId">The client's message ID. Must not be null.</param>
        /// <param name="taskId">The ID of the task the message belongs to. Must not be null.</param>
        /// <param name="context">The call. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>Null when the claim is granted; otherwise the task ID of the first claim.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public Task<string?> ClaimMessageAsync(string messageId, string taskId, A2ACallContext context, CancellationToken token)
        {
            if (taskId == null) throw new ArgumentNullException(nameof(taskId));
            string key = ClaimKey(messageId, context);
            lock (_Lock)
            {
                if (_Claims.TryGetValue(key, out string? owner)) return Task.FromResult<string?>(owner);
                _Claims[key] = taskId;
                _ClaimOrder.Enqueue(key);

                // A released claim leaves its place in the queue behind, so the queue is bounded too.
                while (_Claims.Count > _MaxMessageClaims || _ClaimOrder.Count > 2L * _MaxMessageClaims) _Claims.Remove(_ClaimOrder.Dequeue());
                return Task.FromResult<string?>(null);
            }
        }

        /// <summary>
        /// Gives up a claim made with the same task ID.
        /// </summary>
        /// <param name="messageId">The client's message ID. Must not be null.</param>
        /// <param name="taskId">The task ID the claim was made with.</param>
        /// <param name="context">The call. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="messageId"/> or <paramref name="context"/> is null.</exception>
        public Task ReleaseMessageAsync(string messageId, string taskId, A2ACallContext context, CancellationToken token)
        {
            string key = ClaimKey(messageId, context);
            lock (_Lock)
            {
                if (_Claims.TryGetValue(key, out string? owner) && StringComparer.Ordinal.Equals(owner, taskId)) _Claims.Remove(key);
            }

            return Task.CompletedTask;
        }

        private AgentTask? Get(string taskId, A2ACallContext? context)
        {
            if (taskId == null) throw new ArgumentNullException(nameof(taskId));
            lock (_Lock)
            {
                return _Tasks.TryGetValue(taskId, out List<A2AStoredTask>? found)
                    ? found.FirstOrDefault(item => item.IsVisibleTo(context, ScopeToPrincipal))?.Task.Clone()
                    : null;
            }
        }

        private void Save(string taskId, AgentTask task, A2ACallContext? context)
        {
            if (taskId == null) throw new ArgumentNullException(nameof(taskId));
            if (task == null) throw new ArgumentNullException(nameof(task));
            AgentTask copy = task.Clone();
            lock (_Lock)
            {
                if (!_Tasks.TryGetValue(taskId, out List<A2AStoredTask>? found))
                {
                    found = new List<A2AStoredTask>(1);
                    _Tasks[taskId] = found;
                }

                int index = found.FindIndex(item => item.IsVisibleTo(context, ScopeToPrincipal));
                if (index >= 0) found[index] = found[index].With(copy);
                else found.Add(new A2AStoredTask(copy, context?.AgentId ?? String.Empty, context?.Tenant ?? String.Empty, context?.Principal, context == null));
            }
        }

        private void Delete(string taskId, A2ACallContext? context)
        {
            if (taskId == null) throw new ArgumentNullException(nameof(taskId));
            lock (_Lock)
            {
                if (!_Tasks.TryGetValue(taskId, out List<A2AStoredTask>? found)) return;
                found.RemoveAll(item => item.IsVisibleTo(context, ScopeToPrincipal));
                if (found.Count == 0) _Tasks.Remove(taskId);
            }
        }

        private ListTasksResponse List(ListTasksRequest? request, A2ACallContext? context)
        {
            request ??= new ListTasksRequest();

            // Stored tasks are never changed in place, so only the page itself is copied.
            List<AgentTask> visible;
            lock (_Lock)
            {
                visible = _Tasks.Values.SelectMany(items => items).Where(item => item.IsVisibleTo(context, ScopeToPrincipal)).Select(item => item.Task).ToList();
            }

            IEnumerable<AgentTask> query = visible;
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
                AgentTask trimmed = task.Clone().WithHistoryTrimmedTo(request.HistoryLength);
                if (request.IncludeArtifacts == false)
                {
                    trimmed.Artifacts = null;
                }

                return trimmed;
            }).ToList();

            int nextOffset = offset + page.Count;
            return new ListTasksResponse
            {
                Tasks = page,
                PageSize = page.Count,
                TotalSize = all.Count,
                NextPageToken = nextOffset < all.Count ? nextOffset.ToString(CultureInfo.InvariantCulture) : string.Empty
            };
        }

        private string ClaimKey(string messageId, A2ACallContext context)
        {
            if (messageId == null) throw new ArgumentNullException(nameof(messageId));
            if (context == null) throw new ArgumentNullException(nameof(context));
            string principal = !ScopeToPrincipal || context.Principal == null ? "-" : "+" + context.Principal;

            // Each part carries its length, because any of them may hold any character.
            return String.Concat(new[] { context.AgentId, context.Tenant, principal, messageId }.Select(part => part.Length.ToString(CultureInfo.InvariantCulture) + ":" + part));
        }
    }
}
