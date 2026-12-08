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
    /// Implements an A2A agent's behavior. <see cref="A2AHttpServer"/> and <see cref="A2AGrpcServer"/> call it
    /// for every <c>SendMessage</c>, <c>SendStreamingMessage</c>, and <c>CancelTask</c> request, and apply the
    /// events it writes to the task store. Implementations must be thread-safe: the server invokes them
    /// concurrently for concurrent requests, each on a background task.
    /// </summary>
    public interface IA2AAgentHandler
    {
        /// <summary>
        /// Handles a new or continuing message. Write task status updates, artifacts, or a direct
        /// <see cref="Message"/> reply to <paramref name="eventQueue"/>, typically through
        /// <see cref="A2ATaskUpdater"/>. The server completes the queue when this method returns, so do not
        /// call <see cref="A2AAgentEventQueue.Complete"/> yourself. For a non-streaming request the first event
        /// determines the response shape (a task or a message). Throwing fails the request; with
        /// <c>returnImmediately</c> the task is marked failed instead.
        /// </summary>
        /// <param name="context">The request context: the message, task and context IDs, configuration, and authenticated caller. Never null.</param>
        /// <param name="eventQueue">The queue that receives the agent's events. Never null.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>A task that completes when the agent has finished handling the message.</returns>
        Task ExecuteAsync(A2ARequestContext context, A2AAgentEventQueue eventQueue, CancellationToken token);

        /// <summary>
        /// Handles a <c>CancelTask</c> request for a task that is not yet terminal. The default implementation
        /// writes a <see cref="TaskState.Canceled"/> status update. Override it to stop in-flight work first, or
        /// to write a different final state.
        /// </summary>
        /// <param name="context">The context of the task being canceled; <see cref="A2ARequestContext.ExistingTask"/> is set. Never null.</param>
        /// <param name="eventQueue">The queue that receives the cancellation events. Never null.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>A task that completes when the cancellation events have been written.</returns>
        async Task CancelAsync(A2ARequestContext context, A2AAgentEventQueue eventQueue, CancellationToken token)
        {
            A2ATaskUpdater updater = new A2ATaskUpdater(eventQueue, context.TaskId, context.ContextId);
            await updater.CancelAsync(token: token).ConfigureAwait(false);
        }
    }
}
