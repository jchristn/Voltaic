namespace Voltaic.A2A
{
    using System;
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
    /// Helper that writes task status and artifact events for one task to an <see cref="A2AAgentEventQueue"/>.
    /// Each status update is stamped with the current UTC time. Thread safety matches the underlying queue.
    /// </summary>
    public sealed class A2ATaskUpdater
    {
        private readonly A2AAgentEventQueue _EventQueue;
        private readonly string _TaskId;
        private readonly string _ContextId;

        /// <summary>
        /// Initializes a new instance of the <see cref="A2ATaskUpdater"/> class.
        /// </summary>
        /// <param name="eventQueue">The queue to write to.</param>
        /// <param name="taskId">The task ID stamped on every event, usually <see cref="A2ARequestContext.TaskId"/>.</param>
        /// <param name="contextId">The context ID stamped on every event, usually <see cref="A2ARequestContext.ContextId"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public A2ATaskUpdater(A2AAgentEventQueue eventQueue, string taskId, string contextId)
        {
            _EventQueue = eventQueue ?? throw new ArgumentNullException(nameof(eventQueue));
            _TaskId = taskId ?? throw new ArgumentNullException(nameof(taskId));
            _ContextId = contextId ?? throw new ArgumentNullException(nameof(contextId));
        }

        /// <summary>
        /// Writes a <see cref="TaskState.Submitted"/> status update.
        /// </summary>
        /// <param name="message">An optional status message. Default is null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the event has been queued.</returns>
        public ValueTask SubmitAsync(Message? message = null, CancellationToken token = default)
        {
            return UpdateStatusAsync(TaskState.Submitted, message, token);
        }

        /// <summary>
        /// Writes a <see cref="TaskState.Working"/> status update.
        /// </summary>
        /// <param name="message">An optional status message. Default is null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the event has been queued.</returns>
        public ValueTask StartAsync(Message? message = null, CancellationToken token = default)
        {
            return UpdateStatusAsync(TaskState.Working, message, token);
        }

        /// <summary>
        /// Writes a <see cref="TaskState.Completed"/> status update, a terminal state.
        /// </summary>
        /// <param name="message">An optional status message. Default is null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the event has been queued.</returns>
        public ValueTask CompleteAsync(Message? message = null, CancellationToken token = default)
        {
            return UpdateStatusAsync(TaskState.Completed, message, token);
        }

        /// <summary>
        /// Writes a <see cref="TaskState.Failed"/> status update, a terminal state.
        /// </summary>
        /// <param name="message">An optional status message. Default is null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the event has been queued.</returns>
        public ValueTask FailAsync(Message? message = null, CancellationToken token = default)
        {
            return UpdateStatusAsync(TaskState.Failed, message, token);
        }

        /// <summary>
        /// Writes a <see cref="TaskState.Canceled"/> status update, a terminal state.
        /// </summary>
        /// <param name="message">An optional status message. Default is null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the event has been queued.</returns>
        public ValueTask CancelAsync(Message? message = null, CancellationToken token = default)
        {
            return UpdateStatusAsync(TaskState.Canceled, message, token);
        }

        /// <summary>
        /// Writes a status update with the given state.
        /// </summary>
        /// <param name="state">The new task state.</param>
        /// <param name="message">An optional status message. Default is null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the event has been queued.</returns>
        public ValueTask UpdateStatusAsync(TaskState state, Message? message = null, CancellationToken token = default)
        {
            return _EventQueue.WriteAsync(new StreamResponse
            {
                StatusUpdate = new TaskStatusUpdateEvent
                {
                    TaskId = _TaskId,
                    ContextId = _ContextId,
                    Status = new TaskStatus
                    {
                        State = state,
                        Message = message,
                        Timestamp = DateTimeOffset.UtcNow
                    }
                }
            }, token);
        }

        /// <summary>
        /// Writes an artifact update.
        /// </summary>
        /// <param name="artifact">The artifact, or an artifact chunk when streaming it in parts.</param>
        /// <param name="append">True to append the parts to a previously sent artifact with the same ID; false (the default) to replace it.</param>
        /// <param name="lastChunk">True (the default) when this is the final chunk of the artifact.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the event has been queued.</returns>
        public ValueTask AddArtifactAsync(Artifact artifact, bool append = false, bool lastChunk = true, CancellationToken token = default)
        {
            return _EventQueue.WriteAsync(new StreamResponse
            {
                ArtifactUpdate = new TaskArtifactUpdateEvent
                {
                    TaskId = _TaskId,
                    ContextId = _ContextId,
                    Artifact = artifact,
                    Append = append,
                    LastChunk = lastChunk
                }
            }, token);
        }

        /// <summary>
        /// Writes a direct message reply. For a non-streaming request whose first event is a message, the
        /// response is that message rather than a task.
        /// </summary>
        /// <param name="message">The reply message.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the event has been queued.</returns>
        public ValueTask ReturnMessageAsync(Message message, CancellationToken token = default)
        {
            return _EventQueue.WriteAsync(new StreamResponse { Message = message }, token);
        }
    }
}
