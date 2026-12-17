namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The answer to an <see cref="A2AEndpointRequest"/>, for the host to write: a status, headers, and either a complete
    /// <see cref="Body"/> or a stream of <see cref="Events"/>. Dispose it when done, also when the client disconnects, so that a
    /// stream ends. Not thread-safe.
    /// </summary>
    public sealed class A2AEndpointResponse : IAsyncDisposable
    {
        private readonly A2AEventStream? _Stream;

        internal A2AEndpointResponse(int statusCode, string? contentType, byte[] body)
        {
            StatusCode = statusCode;
            Body = body;
            if (contentType != null) Headers["Content-Type"] = contentType;
        }

        internal A2AEndpointResponse(A2AEventStream stream)
        {
            StatusCode = 200;
            Body = ReadOnlyMemory<byte>.Empty;
            Headers["Content-Type"] = "text/event-stream";
            _Stream = stream;
            Events = stream.ReadAsync();
        }

        /// <summary>
        /// Gets the HTTP status code.
        /// </summary>
        public int StatusCode { get; }

        /// <summary>
        /// Gets the response headers, including <c>Content-Type</c> when there is content. <c>Content-Length</c> is left to the
        /// host. The host may add its own.
        /// </summary>
        public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets the complete body. Empty when the response has none or is a stream.
        /// </summary>
        public ReadOnlyMemory<byte> Body { get; }

        /// <summary>
        /// Gets the stream of Server-Sent Events, or null when the response has a <see cref="Body"/>. Each item is ready to
        /// write; write and flush it at once. It can be enumerated only once. When enumeration throws, the stream failed and the
        /// headers are already sent, so close the connection without ending the response normally.
        /// </summary>
        public IAsyncEnumerable<ReadOnlyMemory<byte>>? Events { get; }

        /// <summary>
        /// Writes the body, or every event as it happens with a flush after each, to a stream such as an ASP.NET Core response
        /// body. Set the status and headers first.
        /// </summary>
        /// <param name="output">The stream to write to. Must not be null.</param>
        /// <param name="token">Cancellation token, normally the one that signals that the client disconnected.</param>
        /// <returns>A task that completes when everything is written.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="output"/> is null.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is canceled.</exception>
        /// <exception cref="A2AProtocolException">Thrown when an HTTP+JSON stream failed after it started; abort the connection. Other exceptions from the agent may be thrown in the same way.</exception>
        public async Task WriteToAsync(Stream output, CancellationToken token = default)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (Events == null)
            {
                if (Body.Length > 0) await output.WriteAsync(Body, token).ConfigureAwait(false);
                return;
            }

            await foreach (ReadOnlyMemory<byte> item in Events.WithCancellation(token).ConfigureAwait(false))
            {
                await output.WriteAsync(item, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Ends the stream, if there is one. The task it reports on keeps running. Safe to call more than once.
        /// </summary>
        /// <returns>A task that completes when the stream's resources are released.</returns>
        public ValueTask DisposeAsync()
        {
            return _Stream == null ? default : _Stream.DisposeAsync();
        }
    }
}
