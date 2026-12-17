namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using Voltaic.Core;

    public sealed partial class A2AHttpServer
    {
        // How long an HTTP+JSON stream waits for its first event before it sends its headers. Errors normally arrive well
        // within it and get a real status; an agent that stays silent longer must not look like a dead server.
        private static readonly TimeSpan _FirstEventWait = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Handles <c>SendStreamingMessage</c>: runs the agent handler and yields each event of the task as it is applied
        /// to the task store. The stream ends after the event that carries a terminal state, even when another caller
        /// caused it (for example by canceling the task) or the handler is still running, and otherwise when the handler
        /// returns. Interrupted states (input required, authentication required) do not end it.
        /// </summary>
        /// <remarks>
        /// On a running server the task outlives the request: when the caller stops reading or disconnects, the handler keeps
        /// running and its events are still saved, so the caller can return with <see cref="SubscribeToTaskAsync"/> or
        /// <see cref="GetTaskAsync"/>. Called in-process on a server that is not running, canceling
        /// <paramref name="token"/> cancels the handler. When the handler throws, the error ends the stream and the task is
        /// saved as failed.
        /// </remarks>
        /// <param name="request">The request. Must contain a message.</param>
        /// <param name="token">Cancellation token for the stream.</param>
        /// <returns>The task's events, in order.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/>, <see cref="A2AErrorCode.TaskNotFound"/>, <see cref="A2AErrorCode.UnsupportedOperation"/>, or <see cref="A2AErrorCode.InternalError"/> under the same conditions as <see cref="SendMessageAsync"/>, and with <see cref="A2AErrorCode.UnsupportedOperation"/> when the Agent Card declares <c>capabilities.streaming</c> false.</exception>
        public async IAsyncEnumerable<StreamResponse> SendStreamingMessageAsync(SendMessageRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token = default)
        {
            EnsureStreamingSupported();
            A2ARequestContext context = await ResolveContextAsync(request, true, token).ConfigureAwait(false);
            IA2AAgentHandler handler = Handler ?? throw new A2AProtocolException(A2AErrorCode.InternalError, "No A2A handler is registered.");
            RegisterMessagePushConfig(context);

            // The stream reads the task's events like any subscriber, so it also sees events other callers cause.
            Channel<StreamResponse> channel = _Notifier.CreateChannel(context.TaskId);

            // The task belongs to the server once it has started: a client that disconnects can come back with
            // SubscribeToTask, so its request ending neither cancels the handler nor stops events from being saved.
            CancellationToken? lifetime = ServerLifetime;
            CancellationTokenSource work = CancellationTokenSource.CreateLinkedTokenSource(lifetime ?? _PushShutdown.Token);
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
                _Notifier.RemoveChannel(context.TaskId, channel);
                channel.Writer.TryComplete();
            }
        }

        /// <summary>
        /// Handles <c>SubscribeToTask</c>: yields the current task, then every later event for it. The subscription ends
        /// after the event that carries a terminal state (completed, failed, canceled, or rejected), when the caller stops
        /// enumerating, or when <paramref name="token"/> is canceled. No event is missed or repeated between the current
        /// task and the later events, and every subscriber of a task sees the same events in the same order.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="token">Cancellation token for the stream.</param>
        /// <returns>The current task followed by its later events.</returns>
        /// <exception cref="A2AProtocolException">Thrown with <see cref="A2AErrorCode.InvalidParams"/> when the ID is missing, <see cref="A2AErrorCode.TaskNotFound"/> when no task has the ID, or <see cref="A2AErrorCode.UnsupportedOperation"/> when the task is terminal or the Agent Card declares <c>capabilities.streaming</c> false.</exception>
        public async IAsyncEnumerable<StreamResponse> SubscribeToTaskAsync(SubscribeToTaskRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token = default)
        {
            EnsureStreamingSupported();
            if (String.IsNullOrWhiteSpace(request.Id)) throw A2AProtocolException.InvalidParams("SubscribeToTask requires id.");

            AgentTask task;
            Channel<StreamResponse> channel;
            using (await _Gates.AcquireAsync(request.Id, token).ConfigureAwait(false))
            {
                AgentTask stored = await _TaskStore.GetTaskAsync(request.Id, token).ConfigureAwait(false) ?? throw A2AProtocolException.TaskNotFound(request.Id);
                if (IsTerminal(stored.Status.State))
                {
                    throw A2AProtocolException.UnsupportedOperation("Cannot subscribe to a terminal task.");
                }

                // A store may return its live object, so the snapshot is copied before the next event can change it.
                task = stored.Clone();
                channel = _Notifier.CreateChannel(request.Id);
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
                _Notifier.RemoveChannel(request.Id, channel);
            }
        }

        // Runs the handler of a streaming send and applies its events. Closes the stream's channel when the handler is done.
        // A handler error reaches the caller through the channel and is recorded on the task, because the caller may have
        // gone away unnoticed and others may be subscribed.
        private async Task RunStreamingAsync(IA2AAgentHandler handler, A2ARequestContext context, ChannelWriter<StreamResponse> stream, CancellationToken token)
        {
            A2AAgentEventQueue queue = new A2AAgentEventQueue();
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
            });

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
        }

        // Writes a stream as the HTTP+JSON binding's SSE response. An error before the first event is thrown while no
        // header has been sent, so the caller can answer with an error status; a later one is thrown after the headers.
        private static async Task SendRestStreamAsync(HttpListenerContext context, IAsyncEnumerable<StreamResponse> source, CancellationToken token)
        {
            // Disposing an enumerator that is still waiting for an event is an error, so a failed write cancels the wait first.
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            IAsyncEnumerator<StreamResponse> events = source.GetAsyncEnumerator(stop.Token);
            await using (events.ConfigureAwait(false))
            {
                Task<bool> next = events.MoveNextAsync().AsTask();
                using (CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    await Task.WhenAny(next, Task.Delay(_FirstEventWait, wait.Token)).ConfigureAwait(false);
                    wait.Cancel();
                }

                if (next.IsFaulted || next.IsCanceled) await next.ConfigureAwait(false);

                try
                {
                    context.Response.StatusCode = 200;
                    context.Response.ContentType = "text/event-stream";
                    context.Response.SendChunked = true;
                    await context.Response.OutputStream.WriteAsync(_SsePrelude, 0, _SsePrelude.Length, token).ConfigureAwait(false);
                    await context.Response.OutputStream.FlushAsync(token).ConfigureAwait(false);
                    while (await next.ConfigureAwait(false))
                    {
                        await SendSseJsonAsync(context.Response, events.Current, token).ConfigureAwait(false);
                        next = events.MoveNextAsync().AsTask();
                    }

                    context.Response.Close();
                }
                catch (Exception ex)
                {
                    if (!next.IsCompleted)
                    {
                        stop.Cancel();
                        await Task.WhenAny(next).ConfigureAwait(false);
                    }

                    throw new A2AStreamFailedException(ex);
                }
            }
        }

        private void EnsureStreamingSupported()
        {
            // Only an explicit false is refused. The specification also asks for an error when the capability is not
            // declared, but agents whose card never set it have been streaming, so that is documented as a relaxation.
            if (AgentCard.Capabilities?.Streaming == false)
            {
                throw A2AProtocolException.UnsupportedOperation("Streaming is not supported by this agent.");
            }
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
