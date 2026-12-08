namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;

    /// <summary>
    /// An unbounded, single-use queue of agent events (<see cref="StreamResponse"/>) between an
    /// <see cref="IA2AAgentHandler"/> and the server. Writing and reading are thread-safe; a queue is read once.
    /// </summary>
    public sealed class A2AAgentEventQueue
    {
        private readonly Channel<StreamResponse> _Channel = Channel.CreateUnbounded<StreamResponse>();

        /// <summary>
        /// Writes an event to the queue.
        /// </summary>
        /// <param name="response">The event: a task, message, status update, or artifact update. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that completes when the event has been queued.</returns>
        /// <exception cref="System.Threading.Channels.ChannelClosedException">Thrown when the queue has been completed.</exception>
        public ValueTask WriteAsync(StreamResponse response, CancellationToken token = default)
        {
            return _Channel.Writer.WriteAsync(response, token);
        }

        /// <summary>
        /// Marks the queue complete so readers finish after the queued events. Calling it more than once has no
        /// further effect.
        /// </summary>
        /// <param name="exception">An optional error; when set, readers throw it after draining the queue. Default is null.</param>
        public void Complete(Exception? exception = null)
        {
            _Channel.Writer.TryComplete(exception);
        }

        /// <summary>
        /// Reads every event until the queue is completed.
        /// </summary>
        /// <param name="token">Cancellation token for the enumeration.</param>
        /// <returns>The queued events, in the order they were written.</returns>
        public IAsyncEnumerable<StreamResponse> ReadAllAsync(CancellationToken token = default)
        {
            return _Channel.Reader.ReadAllAsync(token);
        }
    }
}
