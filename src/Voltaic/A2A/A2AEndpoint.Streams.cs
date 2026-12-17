namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;

    public sealed partial class A2AEndpoint
    {
        /// <summary>
        /// Handles <c>SendStreamingMessage</c>: runs the agent handler and yields each event of the task as it is applied to the
        /// task store. The stream ends after the event that carries a terminal state, even when another caller caused it or the
        /// handler is still running, and otherwise when the handler returns. Interrupted states (input required,
        /// authentication required) do not end it.
        /// </summary>
        /// <remarks>
        /// The task outlives the request: when the caller stops reading or cancels <paramref name="token"/>, the handler keeps
        /// running until it is done or the endpoint is disposed, and its events are still saved. The caller can return with
        /// <see cref="SubscribeToTaskAsync"/> or <see cref="GetTaskAsync"/>. When the handler throws, the error ends the stream
        /// and the task is saved as failed.
        /// </remarks>
        /// <param name="request">The request. Must contain a message.</param>
        /// <param name="context">The call. Null acts for the hosting application (see the class remarks).</param>
        /// <param name="token">Cancellation token for the stream.</param>
        /// <returns>The task's events, in order.</returns>
        /// <exception cref="A2AProtocolException">Thrown under the same conditions as <see cref="SendMessageAsync"/>, and with <see cref="A2AErrorCode.UnsupportedOperation"/> when the Agent Card declares <c>capabilities.streaming</c> false.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        public async IAsyncEnumerable<StreamResponse> SendStreamingMessageAsync(SendMessageRequest request, A2ACallContext? context = null, [EnumeratorCancellation] CancellationToken token = default)
        {
            A2AAgentCall call = await ResolveAgentAsync(context, request?.Tenant, token).ConfigureAwait(false);
            await foreach (StreamResponse item in SendStreamingCoreAsync(call, request, token).ConfigureAwait(false)) yield return item;
        }

        /// <summary>
        /// Handles <c>SubscribeToTask</c>: yields the current task, then every later event for it. The subscription ends after
        /// the event that carries a terminal state, when the caller stops enumerating, or when <paramref name="token"/> is
        /// canceled. No event is missed or repeated between the current task and the later events, and every subscriber of a
        /// task sees the same events in the same order. Only events of this process are seen.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="context">The call. Null acts for the hosting application (see the class remarks).</param>
        /// <param name="token">Cancellation token for the stream.</param>
        /// <returns>The current task followed by its later events.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the ID is missing, <see cref="A2AErrorCode.TaskNotFound"/> when the task does not exist or the caller may not see it, <see cref="A2AErrorCode.UnsupportedOperation"/> when the task is terminal or the Agent Card declares <c>capabilities.streaming</c> false, or <see cref="A2AErrorCode.InvalidRequest"/> when there is no such agent.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        public async IAsyncEnumerable<StreamResponse> SubscribeToTaskAsync(SubscribeToTaskRequest request, A2ACallContext? context = null, [EnumeratorCancellation] CancellationToken token = default)
        {
            A2AAgentCall call = await ResolveAgentAsync(context, request?.Tenant, token).ConfigureAwait(false);
            await foreach (StreamResponse item in SubscribeCoreAsync(call, request, token).ConfigureAwait(false)) yield return item;
        }

        private async IAsyncEnumerable<StreamResponse> SendStreamingCoreAsync(A2AAgentCall call, SendMessageRequest? request, [EnumeratorCancellation] CancellationToken token)
        {
            EnsureStreamingSupported(call);
            A2ARequestContext context = await ResolveContextAsync(call, request, true, token).ConfigureAwait(false);
            if (context.RepeatOf != null)
            {
                await foreach (StreamResponse item in FollowTaskAsync(call, context.RepeatOf.Id, true, token).ConfigureAwait(false)) yield return item;
                yield break;
            }

            IA2AAgentHandler handler = await PrepareStreamingAsync(context, token).ConfigureAwait(false);

            // The stream reads the task's events like any subscriber, so it also sees events other callers cause.
            string key = call.TaskKey(context.TaskId);
            Channel<StreamResponse> channel = _Notifier.CreateChannel(key);

            // The task belongs to the endpoint once it has started: a client that disconnects can come back with
            // SubscribeToTask, so its request ending neither cancels the handler nor stops events from being saved.
            CancellationToken? lifetime = Lifetime;
            CancellationTokenSource work = CancellationTokenSource.CreateLinkedTokenSource(lifetime ?? _ShutdownToken, _ShutdownToken);
            CancellationTokenRegistration callerCanceled = lifetime == null ? token.Register(Cancel, work) : default;
            Task run = Task.Run(() => RunStreamingAsync(handler, context, channel.Writer, work.Token));
            _ = run.ContinueWith(
                _ =>
                {
                    callerCanceled.Dispose();
                    work.Dispose();
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);

            try
            {
                await foreach (StreamResponse item in channel.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    // A handler may still clean up after its task ended; a caller that cancels after reading the whole
                    // stream must not interrupt that.
                    bool ended = EndsStream(item);
                    if (ended) callerCanceled.Unregister();
                    yield return item;
                    if (ended) break;
                }
            }
            finally
            {
                _Notifier.RemoveChannel(key, channel);
                channel.Writer.TryComplete();
            }
        }

        private async IAsyncEnumerable<StreamResponse> SubscribeCoreAsync(A2AAgentCall call, SubscribeToTaskRequest? request, [EnumeratorCancellation] CancellationToken token)
        {
            EnsureStreamingSupported(call);
            if (String.IsNullOrWhiteSpace(request?.Id)) throw A2AProtocolException.InvalidParams("SubscribeToTask requires id.");
            await foreach (StreamResponse item in FollowTaskAsync(call, request.Id, false, token).ConfigureAwait(false)) yield return item;
        }

        // Yields a task and then its later events. A terminal task is an error, or the only item with allowTerminal.
        private async IAsyncEnumerable<StreamResponse> FollowTaskAsync(A2AAgentCall call, string taskId, bool allowTerminal, [EnumeratorCancellation] CancellationToken token)
        {
            AgentTask task;
            Channel<StreamResponse>? channel = null;
            string key = call.TaskKey(taskId);
            using (await _Gates.AcquireAsync(key, token).ConfigureAwait(false))
            {
                AgentTask stored = await RequireTaskAsync(call, taskId, token).ConfigureAwait(false);
                bool ended = IsTerminal(stored.Status.State);
                if (ended && !allowTerminal) throw A2AProtocolException.UnsupportedOperation("Cannot subscribe to a terminal task.");

                // A store may return its live object, so the snapshot is copied before the next event can change it.
                task = stored.Clone();
                if (!ended) channel = _Notifier.CreateChannel(key);
            }

            if (channel == null)
            {
                yield return new StreamResponse { Task = task };
                yield break;
            }

            try
            {
                yield return new StreamResponse { Task = task };
                await foreach (StreamResponse item in channel.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    yield return item;
                    if (EndsStream(item)) yield break;
                }
            }
            finally
            {
                _Notifier.RemoveChannel(key, channel);
            }
        }

        private async Task<IA2AAgentHandler> PrepareStreamingAsync(A2ARequestContext context, CancellationToken token)
        {
            try
            {
                IA2AAgentHandler handler = HandlerOf(context.AgentCall!);
                await RegisterMessagePushConfigAsync(context, token).ConfigureAwait(false);
                return handler;
            }
            catch
            {
                await FinishClaimAsync(context, true).ConfigureAwait(false);
                throw;
            }
        }

        // Runs the handler of a streaming send and applies its events. Closes the stream's channel when the handler is done.
        // A handler error reaches the caller through the channel and is recorded on the task, because the caller may have
        // gone away unnoticed and others may be subscribed.
        private async Task RunStreamingAsync(IA2AAgentHandler handler, A2ARequestContext context, ChannelWriter<StreamResponse> stream, CancellationToken token)
        {
            A2AAgentEventQueue queue = new A2AAgentEventQueue();
            Task handlerTask = Task.Run(() => ExecuteAgentAsync(handler, context, queue, "streaming", token));
            bool failed = false;

            try
            {
                await foreach (StreamResponse item in queue.ReadAllAsync(token).ConfigureAwait(false))
                {
                    await ApplyEventAsync(item, context, token).ConfigureAwait(false);
                }

                await handlerTask.ConfigureAwait(false);
                stream.TryComplete();
            }
            catch (Exception ex)
            {
                failed = true;
                stream.TryComplete(ex);
                if (!(ex is OperationCanceledException && token.IsCancellationRequested))
                {
                    LogMessage($"A2A streaming handler error: {ex.Message}");
                    try
                    {
                        await ApplyHandlerFailureAsync(context).ConfigureAwait(false);
                    }
                    catch (Exception storeError)
                    {
                        LogMessage($"A2A task {context.TaskId} could not be marked as failed: {storeError.Message}");
                    }
                }

                // The handler may still be running when saving an event failed. Wait, so its token outlives it.
                await Task.WhenAny(handlerTask).ConfigureAwait(false);
            }
            finally
            {
                await FinishClaimAsync(context, failed).ConfigureAwait(false);
            }
        }

        private static void EnsureStreamingSupported(A2AAgentCall call)
        {
            // Only an explicit false is refused. The specification also asks for an error when the capability is not
            // declared, but agents whose card never set it have been streaming, so that is documented as a relaxation.
            if (call.Agent.Card.Capabilities?.Streaming == false) throw A2AProtocolException.UnsupportedOperation("Streaming is not supported by this agent.");
        }

        private static bool EndsStream(StreamResponse item)
        {
            TaskStatus? status = item.Task?.Status ?? item.StatusUpdate?.Status;
            return status != null && IsTerminal(status.State);
        }

        private static void Cancel(object? source)
        {
            try
            {
                ((CancellationTokenSource)source!).Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
