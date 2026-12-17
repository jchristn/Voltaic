namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    public sealed partial class A2AEndpoint
    {
        /// <summary>
        /// Handles <c>SendMessage</c>: resolves or creates the task, runs the agent handler, applies its events to the task
        /// store, and returns the resulting task or message. With <c>configuration.returnImmediately</c> the task is saved as
        /// submitted and returned at once while the handler runs in the background.
        /// </summary>
        /// <param name="request">The request. Must contain a message. Its message gets its <c>taskId</c> and <c>contextId</c> filled in.</param>
        /// <param name="context">The call. Null acts for the hosting application (see the class remarks).</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The response, carrying either a task or a message.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the request or message is missing or the push notification URL is not allowed, <see cref="A2AErrorCode.TaskNotFound"/> when the message references a task that does not exist or that the caller may not see, <see cref="A2AErrorCode.UnsupportedOperation"/> when the task is terminal, <see cref="A2AErrorCode.PushNotificationNotSupported"/> when a push notification configuration is supplied but the Agent Card does not advertise push notifications, <see cref="A2AErrorCode.InternalError"/> when the agent has no handler, <see cref="A2AErrorCode.InvalidAgentResponse"/> when the handler produces no events, or <see cref="A2AErrorCode.InvalidRequest"/> when there is no such agent.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        public Task<SendMessageResponse> SendMessageAsync(SendMessageRequest request, A2ACallContext? context = null, CancellationToken token = default)
        {
            return SendAsync(request, context, false, token);
        }

        /// <summary>
        /// Handles <c>GetTask</c>: returns a stored task, with history trimmed to <c>historyLength</c> when set.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="context">The call. Null acts for the hosting application (see the class remarks).</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The task.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the ID is missing or <c>historyLength</c> is negative, <see cref="A2AErrorCode.TaskNotFound"/> when the task does not exist or the caller may not see it, or <see cref="A2AErrorCode.InvalidRequest"/> when there is no such agent.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        public async Task<AgentTask> GetTaskAsync(GetTaskRequest request, A2ACallContext? context = null, CancellationToken token = default)
        {
            return await GetTaskCoreAsync(await ResolveAgentAsync(context, request?.Tenant, token).ConfigureAwait(false), request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Handles <c>ListTasks</c> by delegating to the agent's task store.
        /// </summary>
        /// <param name="request">The request. Null is treated as an empty request.</param>
        /// <param name="context">The call. Null acts for the hosting application (see the class remarks).</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>One page of the tasks the caller may see.</returns>
        /// <exception cref="A2AProtocolException">Thrown by the store, for example with <see cref="A2AErrorCode.InvalidParams"/> for an invalid page token, or with <see cref="A2AErrorCode.InvalidRequest"/> when there is no such agent.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        public async Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, A2ACallContext? context = null, CancellationToken token = default)
        {
            return await ListTasksCoreAsync(await ResolveAgentAsync(context, request?.Tenant, token).ConfigureAwait(false), request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Handles <c>CancelTask</c>: calls <see cref="IA2AAgentHandler.CancelAsync"/>, applies its events, and returns the
        /// updated task.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="context">The call. Null acts for the hosting application (see the class remarks).</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The task after cancellation.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the ID is missing, <see cref="A2AErrorCode.TaskNotFound"/> when the task does not exist or the caller may not see it, <see cref="A2AErrorCode.TaskNotCancelable"/> when the task is terminal, <see cref="A2AErrorCode.InternalError"/> when the agent has no handler, or <see cref="A2AErrorCode.InvalidRequest"/> when there is no such agent.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        public async Task<AgentTask> CancelTaskAsync(CancelTaskRequest request, A2ACallContext? context = null, CancellationToken token = default)
        {
            return await CancelTaskCoreAsync(await ResolveAgentAsync(context, request?.Tenant, token).ConfigureAwait(false), request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Handles <c>CreateTaskPushNotificationConfig</c>: stores a push notification configuration for a task, replacing any
        /// with the same configuration ID. The ID is the request's, the config's, or a new one.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="context">The call. Null acts for the hosting application (see the class remarks).</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The stored configuration.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when the Agent Card does not advertise push notifications, <see cref="A2AErrorCode.InvalidParams"/> when the task ID is missing or the webhook URL is missing or not allowed (see <see cref="PushNotificationAddressPolicy"/>), <see cref="A2AErrorCode.TaskNotFound"/> when the task does not exist or the caller may not see it, or <see cref="A2AErrorCode.InvalidRequest"/> when there is no such agent.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        public async Task<TaskPushNotificationConfig> CreateTaskPushNotificationConfigAsync(CreateTaskPushNotificationConfigRequest request, A2ACallContext? context = null, CancellationToken token = default)
        {
            return await CreatePushConfigCoreAsync(await ResolveAgentAsync(context, request?.Tenant, token).ConfigureAwait(false), request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Handles <c>GetTaskPushNotificationConfig</c>: returns one stored configuration.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="context">The call. Null acts for the hosting application (see the class remarks).</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The configuration.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when push notifications are not advertised, <see cref="A2AErrorCode.InvalidParams"/> when an ID is missing, <see cref="A2AErrorCode.TaskNotFound"/> when the task does not exist, the caller may not see it, or it has no configuration with that ID, or <see cref="A2AErrorCode.InvalidRequest"/> when there is no such agent.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        public async Task<TaskPushNotificationConfig> GetTaskPushNotificationConfigAsync(GetTaskPushNotificationConfigRequest request, A2ACallContext? context = null, CancellationToken token = default)
        {
            return await GetPushConfigCoreAsync(await ResolveAgentAsync(context, request?.Tenant, token).ConfigureAwait(false), request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Handles <c>ListTaskPushNotificationConfigs</c>: returns a task's configurations ordered by ID; empty when there are
        /// none.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="context">The call. Null acts for the hosting application (see the class remarks).</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The configurations.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when push notifications are not advertised, <see cref="A2AErrorCode.InvalidParams"/> when the task ID is missing, <see cref="A2AErrorCode.TaskNotFound"/> when the task does not exist or the caller may not see it, or <see cref="A2AErrorCode.InvalidRequest"/> when there is no such agent.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        public async Task<ListTaskPushNotificationConfigResponse> ListTaskPushNotificationConfigAsync(ListTaskPushNotificationConfigRequest request, A2ACallContext? context = null, CancellationToken token = default)
        {
            return await ListPushConfigsCoreAsync(await ResolveAgentAsync(context, request?.Tenant, token).ConfigureAwait(false), request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Handles <c>DeleteTaskPushNotificationConfig</c>: removes a configuration so no further notifications are sent to it.
        /// Removing an unknown configuration of an existing task has no effect.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="context">The call. Null acts for the hosting application (see the class remarks).</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>A task that completes when the configuration is removed.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.PushNotificationNotSupported"/> when push notifications are not advertised, <see cref="A2AErrorCode.InvalidParams"/> when the task ID is missing, <see cref="A2AErrorCode.TaskNotFound"/> when the task does not exist or the caller may not see it, or <see cref="A2AErrorCode.InvalidRequest"/> when there is no such agent.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        public async Task DeleteTaskPushNotificationConfigAsync(DeleteTaskPushNotificationConfigRequest request, A2ACallContext? context = null, CancellationToken token = default)
        {
            await DeletePushConfigCoreAsync(await ResolveAgentAsync(context, request?.Tenant, token).ConfigureAwait(false), request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Handles <c>GetExtendedAgentCard</c>: returns the card from <see cref="A2AAgent.ExtendedCardSelector"/> or
        /// <see cref="A2AAgent.ExtendedCard"/>.
        /// </summary>
        /// <param name="request">The request. Null is treated as an empty request.</param>
        /// <param name="context">The call. Null acts for the hosting application (see the class remarks).</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The extended Agent Card.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.UnsupportedOperation"/> when the Agent Card does not advertise an extended card, <see cref="A2AErrorCode.ExtendedAgentCardNotConfigured"/> when there is none for the caller, or <see cref="A2AErrorCode.InvalidRequest"/> when there is no such agent.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        public async Task<AgentCard> GetExtendedAgentCardAsync(GetExtendedAgentCardRequest? request = null, A2ACallContext? context = null, CancellationToken token = default)
        {
            return ExtendedCardOf(await ResolveAgentAsync(context, request?.Tenant, token).ConfigureAwait(false));
        }

        internal async Task<SendMessageResponse> SendAsync(SendMessageRequest? request, A2ACallContext? context, bool streaming, CancellationToken token)
        {
            return await SendCoreAsync(await ResolveAgentAsync(context, request?.Tenant, token).ConfigureAwait(false), request, streaming, token).ConfigureAwait(false);
        }

        private async Task<SendMessageResponse> SendCoreAsync(A2AAgentCall call, SendMessageRequest? request, bool streaming, CancellationToken token)
        {
            A2ARequestContext context = await ResolveContextAsync(call, request, streaming, token).ConfigureAwait(false);
            if (context.RepeatOf != null) return new SendMessageResponse { Task = context.RepeatOf.WithHistoryTrimmedTo(context.Configuration?.HistoryLength) };

            Exception? failure = null;
            try
            {
                IA2AAgentHandler handler = HandlerOf(call);
                await RegisterMessagePushConfigAsync(context, token).ConfigureAwait(false);

                if (!streaming && context.Configuration?.ReturnImmediately == true)
                {
                    AgentTask accepted = await SaveAcceptedTaskAsync(context, token).ConfigureAwait(false);
                    CancellationToken backgroundToken = Lifetime ?? token;
                    _ = Task.Run(() => ExecuteHandlerAndApplyEventsAsync(handler, context, backgroundToken), backgroundToken);
                    return new SendMessageResponse { Task = accepted };
                }

                using CancellationTokenSource work = CancellationTokenSource.CreateLinkedTokenSource(token, _ShutdownToken);
                return await ExecuteBlockingAsync(handler, context, work.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure = ex;
                throw;
            }
            finally
            {
                await FinishClaimAsync(context, failure != null).ConfigureAwait(false);
            }
        }

        private async Task<SendMessageResponse> ExecuteBlockingAsync(IA2AAgentHandler handler, A2ARequestContext context, CancellationToken token)
        {
            A2AAgentCall call = context.AgentCall!;
            A2AAgentEventQueue queue = new A2AAgentEventQueue();
            Task handlerTask = Task.Run(() => ExecuteAgentAsync(handler, context, queue, "blocking", token), token);

            SendMessageResponse? first = null;
            await foreach (StreamResponse item in queue.ReadAllAsync(token).ConfigureAwait(false))
            {
                await ApplyEventAsync(item, context, token).ConfigureAwait(false);
                if (first != null) continue;
                if (item.Task != null) first = new SendMessageResponse { Task = item.Task };
                else if (item.Message != null) first = new SendMessageResponse { Message = item.Message };
                else
                {
                    AgentTask? projected = await call.Store.GetTaskAsync(context.TaskId, call.Context, token).ConfigureAwait(false);
                    if (projected != null) first = new SendMessageResponse { Task = projected };
                }
            }

            await handlerTask.ConfigureAwait(false);

            if (first?.Task != null) first.Task = await call.Store.GetTaskAsync(context.TaskId, call.Context, token).ConfigureAwait(false) ?? first.Task;
            return first ?? throw new A2AProtocolException(A2AErrorCode.InvalidAgentResponse, "Agent handler did not produce a response.");
        }

        private async Task ExecuteHandlerAndApplyEventsAsync(IA2AAgentHandler handler, A2ARequestContext context, CancellationToken token)
        {
            A2AAgentEventQueue queue = new A2AAgentEventQueue();
            Task handlerTask = Task.Run(() => ExecuteAgentAsync(handler, context, queue, "background", token), token);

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
                await ApplyHandlerFailureAsync(context).ConfigureAwait(false);
            }
        }

        // Runs the agent handler for one task as the agent stage (span "a2a.agent execute" and voltaic.a2a.agent.duration),
        // then completes its queue.
        private async Task ExecuteAgentAsync(IA2AAgentHandler handler, A2ARequestContext context, A2AAgentEventQueue queue, string mode, CancellationToken token)
        {
            TagList tags = new TagList { { VoltaicTelemetryNames.AttrKind, mode } };
            using VoltaicOperation? operation = VoltaicOperation.Start(VoltaicInstruments.A2AAgentDuration, null, VoltaicTelemetryNames.SpanA2AAgentExecute, ActivityKind.Internal, tags);
            operation?.SetSpanTag(VoltaicTelemetryNames.AttrA2ATaskId, context.TaskId);
            A2ACallerContext.Set(this, context.Call);
            try
            {
                await handler.ExecuteAsync(context, queue, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                operation?.Fail(ex);
                throw;
            }
            finally
            {
                queue.Complete();
            }
        }

        private async Task CancelAgentAsync(IA2AAgentHandler handler, A2ARequestContext context, A2AAgentEventQueue queue, CancellationToken token)
        {
            A2ACallerContext.Set(this, context.Call);
            await handler.CancelAsync(context, queue, token).ConfigureAwait(false);
        }

        // Records a handler error on the task, so that pollers and subscribers are not left waiting. The text is generic; the
        // detail is logged.
        private async Task ApplyHandlerFailureAsync(A2ARequestContext context)
        {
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

        private async Task<AgentTask> SaveAcceptedTaskAsync(A2ARequestContext context, CancellationToken token)
        {
            A2AAgentCall call = context.AgentCall!;
            using A2ATaskGate gate = await _Gates.AcquireAsync(call.TaskKey(context.TaskId), token).ConfigureAwait(false);

            // The task may have moved on, or ended, since the request was resolved.
            AgentTask? current = context.ExistingTask == null ? null : await call.Store.GetTaskAsync(context.TaskId, call.Context, token).ConfigureAwait(false) ?? context.ExistingTask;
            if (current != null && IsTerminal(current.Status.State)) throw A2AProtocolException.UnsupportedOperation("Task is terminal and cannot accept new messages.");

            AgentTask task = current?.Clone() ?? new AgentTask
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
            if (!task.History.Any(message => message.MessageId == context.Message.MessageId)) task.History.Add(context.Message);

            await call.Store.SaveTaskAsync(task.Id, task, call.Context, token).ConfigureAwait(false);
            context.Claim?.MarkSaved();
            return task.WithHistoryTrimmedTo(context.Configuration?.HistoryLength);
        }

        private static async Task<AgentTask> GetTaskCoreAsync(A2AAgentCall call, GetTaskRequest? request, CancellationToken token)
        {
            if (String.IsNullOrWhiteSpace(request?.Id)) throw A2AProtocolException.InvalidParams("GetTask requires id.");
            if (request.HistoryLength < 0) throw A2AProtocolException.InvalidParams("historyLength must be non-negative.");
            return (await RequireTaskAsync(call, request.Id, token).ConfigureAwait(false)).WithHistoryTrimmedTo(request.HistoryLength);
        }

        private static Task<ListTasksResponse> ListTasksCoreAsync(A2AAgentCall call, ListTasksRequest? request, CancellationToken token)
        {
            return call.Store.ListTasksAsync(request ?? new ListTasksRequest(), call.Context, token);
        }

        private async Task<AgentTask> CancelTaskCoreAsync(A2AAgentCall call, CancelTaskRequest? request, CancellationToken token)
        {
            if (String.IsNullOrWhiteSpace(request?.Id)) throw A2AProtocolException.InvalidParams("CancelTask requires id.");
            AgentTask task = await RequireTaskAsync(call, request.Id, token).ConfigureAwait(false);
            if (IsTerminal(task.Status.State)) throw new A2AProtocolException(A2AErrorCode.TaskNotCancelable, "Task is already terminal.");

            IA2AAgentHandler handler = HandlerOf(call);
            A2ARequestContext context = new A2ARequestContext
            {
                ExistingTask = task,
                TaskId = task.Id,
                ContextId = task.ContextId,
                Message = task.History?.LastOrDefault() ?? new Message { Role = Role.User, MessageId = string.Empty },
                Metadata = request.Metadata,
                Principal = call.Context.Principal,
                Claims = call.Context.Caller?.Claims,
                Call = call.Context,
                AgentCall = call
            };
            A2AAgentEventQueue queue = new A2AAgentEventQueue();
            await CancelAgentAsync(handler, context, queue, token).ConfigureAwait(false);
            queue.Complete();
            await foreach (StreamResponse item in queue.ReadAllAsync(token).ConfigureAwait(false))
            {
                await ApplyEventAsync(item, context, token).ConfigureAwait(false);
            }

            return await RequireTaskAsync(call, request.Id, token).ConfigureAwait(false);
        }

        private async Task<TaskPushNotificationConfig> CreatePushConfigCoreAsync(A2AAgentCall call, CreateTaskPushNotificationConfigRequest? request, CancellationToken token)
        {
            EnsurePushNotificationsSupported(call);
            if (request == null) throw A2AProtocolException.InvalidParams("CreateTaskPushNotificationConfig requires params.");
            if (String.IsNullOrWhiteSpace(request.TaskId)) throw A2AProtocolException.InvalidParams("TaskId is required.");
            await RequireTaskAsync(call, request.TaskId, token).ConfigureAwait(false);

            string configId = String.IsNullOrWhiteSpace(request.ConfigId) ? request.Config?.Id ?? Guid.NewGuid().ToString("N") : request.ConfigId;
            return await StorePushConfigAsync(call, request.TaskId, configId, request.Config, token).ConfigureAwait(false);
        }

        private static async Task<TaskPushNotificationConfig> GetPushConfigCoreAsync(A2AAgentCall call, GetTaskPushNotificationConfigRequest? request, CancellationToken token)
        {
            EnsurePushNotificationsSupported(call);
            if (String.IsNullOrWhiteSpace(request?.TaskId)) throw A2AProtocolException.InvalidParams("TaskId is required.");
            if (String.IsNullOrWhiteSpace(request.ConfigId)) throw A2AProtocolException.InvalidParams("The push notification configuration ID is required.");
            await RequireTaskAsync(call, request.TaskId, token).ConfigureAwait(false);

            return await call.Agent.PushConfigStore.GetAsync(request.TaskId, request.ConfigId, call.Context, token).ConfigureAwait(false)
                ?? throw new A2AProtocolException(A2AErrorCode.TaskNotFound, $"Push notification configuration '{request.ConfigId}' was not found for task '{request.TaskId}'.");
        }

        private static async Task<ListTaskPushNotificationConfigResponse> ListPushConfigsCoreAsync(A2AAgentCall call, ListTaskPushNotificationConfigRequest? request, CancellationToken token)
        {
            EnsurePushNotificationsSupported(call);
            if (String.IsNullOrWhiteSpace(request?.TaskId)) throw A2AProtocolException.InvalidParams("TaskId is required.");
            await RequireTaskAsync(call, request.TaskId, token).ConfigureAwait(false);
            IReadOnlyList<TaskPushNotificationConfig> configs = await call.Agent.PushConfigStore.ListAsync(request.TaskId, call.Context, token).ConfigureAwait(false);
            return new ListTaskPushNotificationConfigResponse { Configs = configs.OrderBy(config => config.Id, StringComparer.Ordinal).ToList() };
        }

        private static async Task DeletePushConfigCoreAsync(A2AAgentCall call, DeleteTaskPushNotificationConfigRequest? request, CancellationToken token)
        {
            EnsurePushNotificationsSupported(call);
            if (String.IsNullOrWhiteSpace(request?.TaskId)) throw A2AProtocolException.InvalidParams("TaskId is required.");
            await RequireTaskAsync(call, request.TaskId, token).ConfigureAwait(false);
            await call.Agent.PushConfigStore.DeleteAsync(request.TaskId, request.ConfigId ?? String.Empty, call.Context, token).ConfigureAwait(false);
        }

        private static AgentCard ExtendedCardOf(A2AAgentCall call)
        {
            if (call.Agent.Card.Capabilities.ExtendedAgentCard != true) throw A2AProtocolException.UnsupportedOperation("Extended Agent Card is not supported.");
            AgentCard? card = call.Agent.ExtendedCardSelector != null ? call.Agent.ExtendedCardSelector(call.Context) : call.Agent.ExtendedCard;
            return card ?? throw new A2AProtocolException(A2AErrorCode.ExtendedAgentCardNotConfigured, "Extended Agent Card is not configured.");
        }

        private static IA2AAgentHandler HandlerOf(A2AAgentCall call)
        {
            return call.Agent.Handler ?? throw new A2AProtocolException(A2AErrorCode.InternalError, "No A2A handler is registered.");
        }

        // The same error whether the task does not exist or the store hides it from the caller.
        private static async Task<AgentTask> RequireTaskAsync(A2AAgentCall call, string taskId, CancellationToken token)
        {
            return await call.Store.GetTaskAsync(taskId, call.Context, token).ConfigureAwait(false) ?? throw A2AProtocolException.TaskNotFound(taskId);
        }

        private async Task<A2ARequestContext> ResolveContextAsync(A2AAgentCall call, SendMessageRequest? request, bool streaming, CancellationToken token)
        {
            if (request == null) throw A2AProtocolException.InvalidParams("SendMessage requires params.");
            if (request.Message == null) throw A2AProtocolException.InvalidParams("SendMessage requires message.");

            string? taskId = String.IsNullOrWhiteSpace(request.Message.TaskId) ? null : request.Message.TaskId;
            AgentTask? existing = taskId == null ? null : await RequireTaskAsync(call, taskId, token).ConfigureAwait(false);
            string resolvedTaskId = taskId ?? Guid.NewGuid().ToString("N");

            A2ARequestContext context = new A2ARequestContext
            {
                SendMessageRequest = request,
                Message = request.Message,
                ExistingTask = existing,
                TaskId = resolvedTaskId,
                ContextId = request.Message.ContextId ?? existing?.ContextId ?? Guid.NewGuid().ToString("N"),
                StreamingResponse = streaming,
                Configuration = request.Configuration,
                Metadata = request.Metadata,
                Principal = call.Context.Principal,
                Claims = call.Context.Caller?.Claims,
                Call = call.Context,
                AgentCall = call
            };

            // A repeat of a message whose task has ended returns that task, so this comes before the terminal check.
            if (DeduplicateMessages && !String.IsNullOrEmpty(request.Message.MessageId))
            {
                await ClaimMessageAsync(context, token).ConfigureAwait(false);
                if (context.RepeatOf != null) return context;
            }

            if (existing != null && IsTerminal(existing.Status.State))
            {
                await FinishClaimAsync(context, true).ConfigureAwait(false);
                throw A2AProtocolException.UnsupportedOperation("Task is terminal and cannot accept new messages.");
            }

            request.Message.TaskId = context.TaskId;
            request.Message.ContextId = context.ContextId;
            return context;
        }

        // Claims the message for this request, or finds the task of its first copy.
        private async Task ClaimMessageAsync(A2ARequestContext context, CancellationToken token)
        {
            A2AAgentCall call = context.AgentCall!;
            A2AMessageClaim claim = new A2AMessageClaim(ActiveMessageKey(call.Context, context.Message.MessageId), context.Message.MessageId, context.TaskId);
            while (true)
            {
                if (_ActiveMessages.TryGetValue(claim.Key, out A2AMessageClaim? active) || !_ActiveMessages.TryAdd(claim.Key, claim))
                {
                    if (active == null) continue;
                    await active.Settled.WaitAsync(token).ConfigureAwait(false);
                    if (!active.IsSaved) continue;
                    context.RepeatOf = await call.Store.GetTaskAsync(active.TaskId, call.Context, token).ConfigureAwait(false) ?? throw AlreadyProcessed(context);
                    return;
                }

                string? owner;
                try
                {
                    owner = await call.Store.ClaimMessageAsync(claim.MessageId, claim.TaskId, call.Context, token).ConfigureAwait(false);
                    if (owner != null) context.RepeatOf = await call.Store.GetTaskAsync(owner, call.Context, token).ConfigureAwait(false) ?? throw AlreadyProcessed(context);
                }
                catch
                {
                    EndActive(claim);
                    throw;
                }

                if (owner == null) context.Claim = claim;
                else EndActive(claim);
                return;
            }
        }

        // Ends the handling of a claimed message. A message that failed before anything was saved may be sent again.
        private async Task FinishClaimAsync(A2ARequestContext context, bool failed)
        {
            A2AMessageClaim? claim = context.Claim;
            if (claim == null) return;
            if (failed && !claim.IsSaved)
            {
                try
                {
                    await context.AgentCall!.Store.ReleaseMessageAsync(claim.MessageId, claim.TaskId, context.Call, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    LogMessage($"A2A message claim for task {claim.TaskId} could not be released: {ex.Message}");
                }
            }

            EndActive(claim);
        }

        private void EndActive(A2AMessageClaim claim)
        {
            // Removed before it settles, so that a waiting repeat finds the place free.
            _ActiveMessages.TryRemove(new KeyValuePair<string, A2AMessageClaim>(claim.Key, claim));
            claim.MarkDone();
        }

        private static A2AProtocolException AlreadyProcessed(A2ARequestContext context)
        {
            return A2AProtocolException.InvalidParams($"Message '{context.Message.MessageId}' was already processed and has no task to return.");
        }

        // Each part carries its length, because any of them may hold any character.
        private static string ActiveMessageKey(A2ACallContext context, string messageId)
        {
            string principal = context.Principal == null ? "-" : "+" + context.Principal;
            return String.Concat(new[] { context.AgentId, context.Tenant, principal, messageId }.Select(part => $"{part.Length}:{part}"));
        }

        // Applies one event of a task: read, change, save, announce, and queue for webhooks, as one step per task.
        private async Task ApplyEventAsync(StreamResponse response, A2ARequestContext context, CancellationToken token)
        {
            A2AAgentCall call = context.AgentCall!;
            string key = call.TaskKey(context.TaskId);
            using A2ATaskGate gate = await _Gates.AcquireAsync(key, token).ConfigureAwait(false);

            AgentTask? current = await call.Store.GetTaskAsync(context.TaskId, call.Context, token).ConfigureAwait(false);
            if (response.Message == null && current != null && IsTerminal(current.Status.State))
            {
                // A terminal task cannot change. A handler that keeps writing after a cancel ends up here.
                string kind = response.Task != null ? "task" : response.StatusUpdate != null ? "status" : "artifact";
                LogMessage($"Ignored a {kind} event for task {context.TaskId}: the task is already {current.Status.State}");
                return;
            }

            AgentTask? updated = A2ATaskProjection.Apply(current, response, context);
            if (updated != null)
            {
                await call.Store.SaveTaskAsync(updated.Id, updated, call.Context, token).ConfigureAwait(false);
                context.Claim?.MarkSaved();
            }

            TaskStatus? status = response.StatusUpdate?.Status ?? response.Task?.Status;
            if (status != null) VoltaicInstruments.TaskTransition(status.State.ToString());

            _Notifier.Notify(key, response);
            await QueuePushNotificationsAsync(call, context.TaskId, response).ConfigureAwait(false);
        }

        private static bool IsTerminal(TaskState state)
        {
            return state == TaskState.Completed ||
                state == TaskState.Failed ||
                state == TaskState.Canceled ||
                state == TaskState.Rejected;
        }
    }
}
