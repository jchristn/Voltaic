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
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using Voltaic.Core;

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
        public async Task<SendMessageResponse> SendMessageAsync(SendMessageRequest request, bool streaming, CancellationToken token = default)
        {
            A2ARequestContext context = await ResolveContextAsync(request, streaming, token).ConfigureAwait(false);
            IA2AAgentHandler handler = Handler ?? throw new A2AProtocolException(A2AErrorCode.InternalError, "No A2A handler is registered.");
            RegisterMessagePushConfig(context);

            if (!streaming && context.Configuration?.ReturnImmediately == true)
            {
                AgentTask accepted = await SaveAcceptedTaskAsync(context, token).ConfigureAwait(false);
                CancellationToken backgroundToken = _TokenSource?.Token ?? token;
                _ = Task.Run(() => ExecuteHandlerAndApplyEventsAsync(handler, context, backgroundToken), backgroundToken);
                return new SendMessageResponse { Task = accepted };
            }

            A2AAgentEventQueue queue = new A2AAgentEventQueue();

            Task handlerTask = Task.Run(async () =>
            {
                try
                {
                    await ExecuteAgentAsync(handler, context, queue, "blocking", token).ConfigureAwait(false);
                }
                finally
                {
                    queue.Complete();
                }
            }, token);

            SendMessageResponse? first = null;
            await foreach (StreamResponse item in queue.ReadAllAsync(token).ConfigureAwait(false))
            {
                await ApplyEventAsync(item, context, token).ConfigureAwait(false);
                if (first == null)
                {
                    if (item.Task != null) first = new SendMessageResponse { Task = item.Task };
                    else if (item.Message != null) first = new SendMessageResponse { Message = item.Message };
                    else if (item.StatusUpdate != null || item.ArtifactUpdate != null)
                    {
                        AgentTask? projected = await _TaskStore.GetTaskAsync(context.TaskId, token).ConfigureAwait(false);
                        if (projected != null)
                        {
                            first = new SendMessageResponse { Task = projected };
                        }
                    }
                }
            }

            await handlerTask.ConfigureAwait(false);

            if (first?.Task != null)
            {
                first.Task = await _TaskStore.GetTaskAsync(context.TaskId, token).ConfigureAwait(false) ?? first.Task;
            }

            return first ?? throw new A2AProtocolException(A2AErrorCode.InvalidAgentResponse, "Agent handler did not produce a response.");
        }

        private async Task ExecuteHandlerAndApplyEventsAsync(IA2AAgentHandler handler, A2ARequestContext context, CancellationToken token)
        {
            A2AAgentEventQueue queue = new A2AAgentEventQueue();
            Task handlerTask = Task.Run(async () =>
            {
                try
                {
                    await ExecuteAgentAsync(handler, context, queue, "background", token).ConfigureAwait(false);
                }
                finally
                {
                    queue.Complete();
                }
            }, token);

            try
            {
                await foreach (StreamResponse item in queue.ReadAllAsync(token).ConfigureAwait(false))
                {
                    await ApplyEventAsync(item, context, token).ConfigureAwait(false);
                }

                await handlerTask.ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                LogMessage($"A2A background handler error: {ex.Message}");
                await ApplyEventAsync(new StreamResponse
                {
                    StatusUpdate = new TaskStatusUpdateEvent
                    {
                        TaskId = context.TaskId,
                        ContextId = context.ContextId,
                        Status = new TaskStatus
                        {
                            State = TaskState.Failed,
                            Timestamp = DateTimeOffset.UtcNow,
                            Message = new Message
                            {
                                Role = Role.Agent,
                                MessageId = Guid.NewGuid().ToString("N"),
                                TaskId = context.TaskId,
                                ContextId = context.ContextId,
                                Parts = new List<Part> { Part.FromText("Agent handler failed.") }
                            }
                        }
                    }
                }, context, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private async Task<AgentTask> SaveAcceptedTaskAsync(A2ARequestContext context, CancellationToken token)
        {
            AgentTask task = context.ExistingTask?.Clone() ?? new AgentTask
            {
                Id = context.TaskId,
                ContextId = context.ContextId,
                History = new List<Message>(),
                Artifacts = new List<Artifact>()
            };

            task.Status = new TaskStatus
            {
                State = TaskState.Submitted,
                Timestamp = DateTimeOffset.UtcNow
            };
            task.History ??= new List<Message>();
            if (!task.History.Any(message => message.MessageId == context.Message.MessageId))
            {
                task.History.Add(context.Message);
            }

            await _TaskStore.SaveTaskAsync(task.Id, task, token).ConfigureAwait(false);
            return task.WithHistoryTrimmedTo(context.Configuration?.HistoryLength);
        }

        /// <summary>
        /// Handles <c>SendStreamingMessage</c>: runs the agent handler and yields each event as it is applied to
        /// the task store.
        /// </summary>
        /// <param name="request">The request. Must contain a message.</param>
        /// <param name="token">Cancellation token for the stream.</param>
        /// <returns>The agent's events, in order.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/>, <see cref="A2AErrorCode.TaskNotFound"/>, <see cref="A2AErrorCode.UnsupportedOperation"/>, or <see cref="A2AErrorCode.InternalError"/> under the same conditions as <see cref="SendMessageAsync"/>.</exception>
        public async IAsyncEnumerable<StreamResponse> SendStreamingMessageAsync(SendMessageRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token = default)
        {
            A2ARequestContext context = await ResolveContextAsync(request, true, token).ConfigureAwait(false);
            A2AAgentEventQueue queue = new A2AAgentEventQueue();
            IA2AAgentHandler handler = Handler ?? throw new A2AProtocolException(A2AErrorCode.InternalError, "No A2A handler is registered.");
            RegisterMessagePushConfig(context);

            Task handlerTask = Task.Run(async () =>
            {
                try
                {
                    await ExecuteAgentAsync(handler, context, queue, "streaming", token).ConfigureAwait(false);
                }
                finally
                {
                    queue.Complete();
                }
            }, token);

            await foreach (StreamResponse item in queue.ReadAllAsync(token).ConfigureAwait(false))
            {
                await ApplyEventAsync(item, context, token).ConfigureAwait(false);
                yield return item;
            }

            await handlerTask.ConfigureAwait(false);
        }

        /// <summary>
        /// Handles <c>GetTask</c>: returns a stored task, with history trimmed to <c>historyLength</c> when set.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The task.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the ID is missing or <c>historyLength</c> is negative, or <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID.</exception>
        public async Task<AgentTask> GetTaskAsync(GetTaskRequest request, CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(request.Id)) throw A2AProtocolException.InvalidParams("GetTask requires id.");
            if (request.HistoryLength < 0) throw A2AProtocolException.InvalidParams("historyLength must be non-negative.");

            AgentTask task = await _TaskStore.GetTaskAsync(request.Id, token).ConfigureAwait(false) ?? throw A2AProtocolException.TaskNotFound(request.Id);
            return task.WithHistoryTrimmedTo(request.HistoryLength);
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
            return _TaskStore.ListTasksAsync(request ?? new ListTasksRequest(), token);
        }

        /// <summary>
        /// Handles <c>CancelTask</c>: calls <see cref="IA2AAgentHandler.CancelAsync"/>, applies its events, and
        /// returns the updated task.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The task after cancellation.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the ID is missing, <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID, <see cref="A2AErrorCode.TaskNotCancelable"/> when the task is terminal, or <see cref="A2AErrorCode.InternalError"/> when no handler is registered.</exception>
        public async Task<AgentTask> CancelTaskAsync(CancelTaskRequest request, CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(request.Id)) throw A2AProtocolException.InvalidParams("CancelTask requires id.");
            AgentTask task = await _TaskStore.GetTaskAsync(request.Id, token).ConfigureAwait(false) ?? throw A2AProtocolException.TaskNotFound(request.Id);
            if (IsTerminal(task.Status.State))
            {
                throw new A2AProtocolException(A2AErrorCode.TaskNotCancelable, "Task is already terminal.");
            }

            A2ARequestContext context = new A2ARequestContext
            {
                ExistingTask = task,
                TaskId = task.Id,
                ContextId = task.ContextId,
                Message = task.History?.LastOrDefault() ?? new Message { Role = Role.User, MessageId = string.Empty },
                Metadata = request.Metadata,
                Principal = A2ACallerContext.Current?.Principal,
                Claims = A2ACallerContext.Current?.Claims
            };
            A2AAgentEventQueue queue = new A2AAgentEventQueue();
            IA2AAgentHandler handler = Handler ?? throw new A2AProtocolException(A2AErrorCode.InternalError, "No A2A handler is registered.");
            await handler.CancelAsync(context, queue, token).ConfigureAwait(false);
            queue.Complete();
            await foreach (StreamResponse item in queue.ReadAllAsync(token).ConfigureAwait(false))
            {
                await ApplyEventAsync(item, context, token).ConfigureAwait(false);
            }

            return await _TaskStore.GetTaskAsync(request.Id, token).ConfigureAwait(false) ?? throw A2AProtocolException.TaskNotFound(request.Id);
        }

        /// <summary>
        /// Handles <c>SubscribeToTask</c>: yields the current task, then every later event for it until the caller
        /// stops enumerating or <paramref name="token"/> is canceled.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the stream.</param>
        /// <returns>The current task followed by its later events.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the ID is missing, <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID, or <see cref="A2AErrorCode.UnsupportedOperation"/> when the task is terminal.</exception>
        public async IAsyncEnumerable<StreamResponse> SubscribeToTaskAsync(SubscribeToTaskRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(request.Id)) throw A2AProtocolException.InvalidParams("SubscribeToTask requires id.");
            AgentTask task = await _TaskStore.GetTaskAsync(request.Id, token).ConfigureAwait(false) ?? throw A2AProtocolException.TaskNotFound(request.Id);
            if (IsTerminal(task.Status.State))
            {
                throw A2AProtocolException.UnsupportedOperation("Cannot subscribe to a terminal task.");
            }

            Channel<StreamResponse> channel = _Notifier.CreateChannel(request.Id);
            try
            {
                yield return new StreamResponse { Task = task };
                await foreach (StreamResponse item in channel.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    yield return item;
                }
            }
            finally
            {
                _Notifier.RemoveChannel(request.Id, channel);
            }
        }

        /// <summary>
        /// Handles <c>CreateTaskPushNotificationConfig</c>: stores a push notification configuration for a task,
        /// replacing any with the same configuration ID. The ID is the request's, the config's, or a new one.
        /// Configurations are held in memory.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The stored configuration.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when the Agent Card does not advertise push notifications, <see cref="A2AErrorCode.InvalidParams"/> when the task ID is missing or the webhook URL is missing or not allowed (see <see cref="PushNotificationUrlValidator"/>), or <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID.</exception>
        public async Task<TaskPushNotificationConfig> CreateTaskPushNotificationConfigAsync(CreateTaskPushNotificationConfigRequest request, CancellationToken token = default)
        {
            EnsurePushNotificationsSupported();
            if (request == null) throw A2AProtocolException.InvalidParams("CreateTaskPushNotificationConfig requires params.");
            if (String.IsNullOrWhiteSpace(request.TaskId)) throw A2AProtocolException.InvalidParams("TaskId is required.");
            await EnsureTaskExistsAsync(request.TaskId, token).ConfigureAwait(false);

            string configId = String.IsNullOrWhiteSpace(request.ConfigId) ? request.Config?.Id ?? Guid.NewGuid().ToString("N") : request.ConfigId;
            return StorePushConfig(request.TaskId, configId, request.Tenant, request.Config);
        }

        /// <summary>
        /// Handles <c>GetTaskPushNotificationConfig</c>: returns one stored configuration.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The configuration.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when push notifications are not advertised, <see cref="A2AErrorCode.InvalidParams"/> when an ID is missing, or <see cref="A2AErrorCode.TaskNotFound"/> when the task does not exist or has no configuration with that ID (the A2A specification uses the not-found error for both).</exception>
        public async Task<TaskPushNotificationConfig> GetTaskPushNotificationConfigAsync(GetTaskPushNotificationConfigRequest request, CancellationToken token = default)
        {
            EnsurePushNotificationsSupported();
            if (request == null || String.IsNullOrWhiteSpace(request.TaskId)) throw A2AProtocolException.InvalidParams("TaskId is required.");
            if (String.IsNullOrWhiteSpace(request.ConfigId)) throw A2AProtocolException.InvalidParams("The push notification configuration ID is required.");
            await EnsureTaskExistsAsync(request.TaskId, token).ConfigureAwait(false);

            if (_PushConfigs.TryGetValue(request.TaskId, out ConcurrentDictionary<string, TaskPushNotificationConfig>? configs) &&
                configs.TryGetValue(request.ConfigId, out TaskPushNotificationConfig? config))
            {
                return config;
            }

            throw new A2AProtocolException(A2AErrorCode.TaskNotFound, $"Push notification configuration '{request.ConfigId}' was not found for task '{request.TaskId}'.");
        }

        /// <summary>
        /// Handles <c>ListTaskPushNotificationConfig</c>: returns a task's configurations ordered by ID; empty when
        /// there are none.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The configurations.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when push notifications are not advertised, <see cref="A2AErrorCode.InvalidParams"/> when the task ID is missing, or <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID.</exception>
        public async Task<ListTaskPushNotificationConfigResponse> ListTaskPushNotificationConfigAsync(ListTaskPushNotificationConfigRequest request, CancellationToken token = default)
        {
            EnsurePushNotificationsSupported();
            if (request == null || String.IsNullOrWhiteSpace(request.TaskId)) throw A2AProtocolException.InvalidParams("TaskId is required.");
            await EnsureTaskExistsAsync(request.TaskId, token).ConfigureAwait(false);
            List<TaskPushNotificationConfig> configs = _PushConfigs.TryGetValue(request.TaskId, out ConcurrentDictionary<string, TaskPushNotificationConfig>? taskConfigs)
                ? taskConfigs.Values.OrderBy(config => config.Id, StringComparer.Ordinal).ToList()
                : new List<TaskPushNotificationConfig>();
            return new ListTaskPushNotificationConfigResponse { Configs = configs };
        }

        /// <summary>
        /// Handles <c>DeleteTaskPushNotificationConfig</c>: removes a configuration so no further notifications are sent
        /// to it. Removing an unknown configuration of an existing task has no effect (the operation is idempotent).
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when push notifications are not advertised, <see cref="A2AErrorCode.InvalidParams"/> when the task ID is missing, or <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID.</exception>
        public async Task DeleteTaskPushNotificationConfigAsync(DeleteTaskPushNotificationConfigRequest request, CancellationToken token = default)
        {
            EnsurePushNotificationsSupported();
            if (request == null || String.IsNullOrWhiteSpace(request.TaskId)) throw A2AProtocolException.InvalidParams("TaskId is required.");
            await EnsureTaskExistsAsync(request.TaskId, token).ConfigureAwait(false);
            if (_PushConfigs.TryGetValue(request.TaskId, out ConcurrentDictionary<string, TaskPushNotificationConfig>? configs))
            {
                configs.TryRemove(request.ConfigId ?? String.Empty, out _);
            }
        }

        private AgentCard GetExtendedAgentCard()
        {
            if (AgentCard.Capabilities.ExtendedAgentCard != true)
            {
                throw A2AProtocolException.UnsupportedOperation("Extended Agent Card is not supported.");
            }

            return ExtendedAgentCard ?? throw new A2AProtocolException(A2AErrorCode.ExtendedAgentCardNotConfigured, "Extended Agent Card is not configured.");
        }

        private async Task<A2ARequestContext> ResolveContextAsync(SendMessageRequest request, bool streaming, CancellationToken token)
        {
            if (request == null) throw A2AProtocolException.InvalidParams("SendMessage requires params.");
            if (request.Message == null) throw A2AProtocolException.InvalidParams("SendMessage requires message.");

            AgentTask? existing = null;
            string? taskId = request.Message.TaskId;
            if (!String.IsNullOrWhiteSpace(taskId))
            {
                existing = await _TaskStore.GetTaskAsync(taskId, token).ConfigureAwait(false) ?? throw A2AProtocolException.TaskNotFound(taskId);
                if (IsTerminal(existing.Status.State))
                {
                    throw A2AProtocolException.UnsupportedOperation("Task is terminal and cannot accept new messages.");
                }
            }

            string resolvedTaskId = taskId ?? Guid.NewGuid().ToString("N");
            string resolvedContextId = request.Message.ContextId ?? existing?.ContextId ?? Guid.NewGuid().ToString("N");
            request.Message.TaskId = resolvedTaskId;
            request.Message.ContextId = resolvedContextId;

            return new A2ARequestContext
            {
                SendMessageRequest = request,
                Message = request.Message,
                ExistingTask = existing,
                TaskId = resolvedTaskId,
                ContextId = resolvedContextId,
                StreamingResponse = streaming,
                Configuration = request.Configuration,
                Metadata = request.Metadata,
                Principal = A2ACallerContext.Current?.Principal,
                Claims = A2ACallerContext.Current?.Claims
            };
        }

        private async Task ApplyEventAsync(StreamResponse response, A2ARequestContext context, CancellationToken token)
        {
            AgentTask? current = await _TaskStore.GetTaskAsync(context.TaskId, token).ConfigureAwait(false);
            AgentTask? updated = A2ATaskProjection.Apply(current, response, context);
            if (updated != null)
            {
                await _TaskStore.SaveTaskAsync(updated.Id, updated, token).ConfigureAwait(false);
            }

            TaskStatus? status = response.StatusUpdate?.Status ?? response.Task?.Status;
            if (status != null) VoltaicInstruments.TaskTransition(status.State.ToString());

            _Notifier.Notify(context.TaskId, response);
            QueuePushNotifications(context.TaskId, response);
        }

        private async Task<object?> DeleteForRpcAsync(DeleteTaskPushNotificationConfigRequest request, CancellationToken token)
        {
            // Awaited directly so errors (for example TaskNotFound) reach the JSON-RPC caller.
            await DeleteTaskPushNotificationConfigAsync(request, token).ConfigureAwait(false);
            return JsonEmptyObject.Instance;
        }

        private async Task EnsureTaskExistsAsync(string taskId, CancellationToken token)
        {
            if (await _TaskStore.GetTaskAsync(taskId, token).ConfigureAwait(false) == null)
            {
                throw A2AProtocolException.TaskNotFound(taskId);
            }
        }
    }
}
