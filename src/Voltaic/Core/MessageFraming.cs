namespace Voltaic.Core
{
    using System;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Provides LSP-style message framing for JSON-RPC 2.0 messages.
    /// Messages are formatted as: Content-Length: {size}\r\n\r\n{json_body}
    /// The reader accepts only the LSP header grammar: every header line must be <c>Content-Length</c>
    /// (exactly once, digits only) or <c>Content-Type</c>, and the complete header block may not exceed
    /// 1024 bytes. Anything else, including an HTTP request line or HTTP headers such as <c>Host</c> or
    /// <c>Origin</c>, raises <see cref="InvalidDataException"/> and the connection is closed, so a web page
    /// cannot drive a TCP server with a cross-protocol <c>fetch()</c>.
    /// </summary>
    public static class MessageFraming
    {
        private const int InitialBufferSize = 4096;
        private const int MaxHeaderSize = 1024; // Reasonable max for "Content-Length: NNNN\r\n\r\n"
        private const string ContentLengthPrefix = "Content-Length:";
        private const string ContentTypePrefix = "Content-Type:";

        /// <summary>
        /// Reads a complete LSP-framed message from a stream.
        /// Handles partial reads, buffering, and multiple messages in the buffer.
        /// </summary>
        /// <param name="stream">The network stream to read from.</param>
        /// <param name="buffer">A reusable buffer for reading. Will be resized if needed.</param>
        /// <param name="bufferOffset">Current offset in the buffer containing unprocessed data.</param>
        /// <param name="bufferCount">Number of unprocessed bytes in the buffer.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="maxMessageSize">The largest body accepted, in bytes; a larger Content-Length throws <see cref="InvalidDataException"/> before the body is read.</param>
        /// <returns>A tuple containing the message string, updated buffer (may be resized), and buffer state (offset, count).</returns>
        /// <exception cref="InvalidDataException">Thrown when the data is not a valid LSP-framed message, the header exceeds 1024 bytes, or the body exceeds <paramref name="maxMessageSize"/>.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled during a read.</exception>
        [Obsolete("Use ReadFrameAsync, which returns MessageFrameReadResult. ReadMessageAsync will be removed in the next major version.")]
        public static async Task<(string? message, byte[] buffer, int newOffset, int newCount)> ReadMessageAsync(
            Stream stream,
            byte[] buffer,
            int bufferOffset,
            int bufferCount,
            CancellationToken token,
            int maxMessageSize = Int32.MaxValue)
        {
            MessageFrameReadResult result = await ReadFrameAsync(stream, buffer, bufferOffset, bufferCount, token, maxMessageSize).ConfigureAwait(false);
            return (result.Message, result.Buffer, result.NewOffset, result.NewCount);
        }

        /// <summary>
        /// Reads a complete LSP-framed message from a stream.
        /// Handles partial reads, buffering, and multiple messages in the buffer: pass the returned
        /// <see cref="MessageFrameReadResult.Buffer"/>, <see cref="MessageFrameReadResult.NewOffset"/>, and
        /// <see cref="MessageFrameReadResult.NewCount"/> to the next call.
        /// Not thread-safe for concurrent calls on the same stream or buffer.
        /// </summary>
        /// <param name="stream">The stream to read from. Must not be null.</param>
        /// <param name="buffer">A reusable buffer for reading (see <see cref="CreateBuffer"/>). Will be replaced by a larger buffer when a message does not fit. Must not be null.</param>
        /// <param name="bufferOffset">Current offset in the buffer containing unprocessed data. Minimum 0.</param>
        /// <param name="bufferCount">Number of unprocessed bytes in the buffer. Minimum 0.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="maxMessageSize">The largest body accepted, in bytes; a larger Content-Length throws <see cref="InvalidDataException"/> before the body is read. Default is <see cref="Int32.MaxValue"/>.</param>
        /// <returns>
        /// The read result. <see cref="MessageFrameReadResult.Message"/> is null when no complete message is available yet
        /// (call again with the returned buffer state) or when the stream ended (<see cref="MessageFrameReadResult.NewCount"/> is 0).
        /// </returns>
        /// <exception cref="InvalidDataException">Thrown when the data is not a valid LSP-framed message, the header exceeds 1024 bytes, or the body exceeds <paramref name="maxMessageSize"/>.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled during a read.</exception>
        public static async Task<MessageFrameReadResult> ReadFrameAsync(
            Stream stream,
            byte[] buffer,
            int bufferOffset,
            int bufferCount,
            CancellationToken token,
            int maxMessageSize = Int32.MaxValue)
        {
            // Try to find a complete message in the current buffer first
            if (TryExtractMessage(buffer, bufferOffset, bufferCount, maxMessageSize, out string? message, out int newOffset, out int newCount))
            {
                return new MessageFrameReadResult(message, buffer, newOffset, newCount);
            }

            // Need to read more data
            // First, consolidate buffer if needed (move unprocessed data to start)
            if (bufferOffset > 0 && bufferCount > 0)
            {
                Buffer.BlockCopy(buffer, bufferOffset, buffer, 0, bufferCount);
                bufferOffset = 0;
            }

            // Ensure buffer has space
            if (bufferCount >= buffer.Length)
            {
                // Buffer is full but no complete message - need larger buffer
                byte[] newBuffer = new byte[buffer.Length * 2];
                Buffer.BlockCopy(buffer, 0, newBuffer, 0, bufferCount);
                buffer = newBuffer;
            }

            // Read more data
            int bytesRead = await stream.ReadAsync(buffer, bufferCount, buffer.Length - bufferCount, token).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                // Stream closed
                return new MessageFrameReadResult(null, buffer, 0, 0);
            }

            bufferCount += bytesRead;

            // Try to extract message again
            if (TryExtractMessage(buffer, 0, bufferCount, maxMessageSize, out message, out newOffset, out newCount))
            {
                return new MessageFrameReadResult(message, buffer, newOffset, newCount);
            }

            // Still no complete message - caller should call again
            return new MessageFrameReadResult(null, buffer, 0, bufferCount);
        }

        /// <summary>
        /// Attempts to extract a complete LSP-framed message from a buffer.
        /// </summary>
        private static bool TryExtractMessage(
            byte[] buffer,
            int offset,
            int count,
            int maxMessageSize,
            out string? message,
            out int newOffset,
            out int newCount)
        {
            message = null;
            newOffset = offset;
            newCount = count;

            if (count < 4) // Minimum: "C\r\n\r\n" is not realistic, but at least need something
            {
                return false;
            }

            // Fail fast on anything that cannot be an LSP header, such as an HTTP request line.
            ValidateHeaderPrefix(buffer, offset, count);

            // Look for "\r\n\r\n" which ends the headers
            int headerEnd = FindHeaderEnd(buffer, offset, count);
            if (headerEnd == -1)
            {
                // No complete header yet
                if (count > MaxHeaderSize)
                {
                    // Header too large, this is probably invalid
                    throw new InvalidDataException("Message header exceeds maximum size");
                }
                return false;
            }

            // Parse Content-Length from header
            int headerLength = headerEnd - offset;
            if (headerLength + 4 > MaxHeaderSize)
            {
                throw new InvalidDataException("Message header exceeds maximum size");
            }

            string header = Encoding.ASCII.GetString(buffer, offset, headerLength);
            int contentLength = ParseContentLength(header);
            if (contentLength > maxMessageSize)
            {
                throw new InvalidDataException($"Message body of {contentLength} bytes exceeds the maximum message size of {maxMessageSize} bytes");
            }

            // Check if we have the complete body
            int bodyStart = headerEnd + 4; // Skip past "\r\n\r\n"
            int totalBytesNeeded = (bodyStart - offset) + contentLength;

            if (count < totalBytesNeeded)
            {
                // Don't have complete message yet
                return false;
            }

            // Extract the message body
            message = Encoding.UTF8.GetString(buffer, bodyStart, contentLength);

            // Calculate new buffer position
            newOffset = offset + totalBytesNeeded;
            newCount = count - totalBytesNeeded;

            return true;
        }

        /// <summary>
        /// Finds the position of "\r\n\r\n" in the buffer.
        /// </summary>
        private static int FindHeaderEnd(byte[] buffer, int offset, int count)
        {
            int end = offset + count - 3; // Need at least 4 chars for "\r\n\r\n"
            for (int i = offset; i < end; i++)
            {
                if (buffer[i] == '\r' &&
                    buffer[i + 1] == '\n' &&
                    buffer[i + 2] == '\r' &&
                    buffer[i + 3] == '\n')
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>
        /// Parses the Content-Length value from the header string. Only Content-Length (exactly once, digits
        /// only) and Content-Type lines are allowed.
        /// </summary>
        private static int ParseContentLength(string header)
        {
            string[] lines = header.Split(new[] { "\r\n" }, StringSplitOptions.None);
            int? contentLength = null;

            foreach (string line in lines)
            {
                if (line.StartsWith(ContentLengthPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (contentLength != null)
                    {
                        throw new InvalidDataException("Duplicate Content-Length header");
                    }

                    string value = line.Substring(ContentLengthPrefix.Length).Trim();
                    if (value.Length == 0 || value.Length > 10 || !value.All(Char.IsDigit) || !int.TryParse(value, out int length))
                    {
                        throw new InvalidDataException("Content-Length header value is invalid");
                    }

                    contentLength = length;
                }
                else if (!line.StartsWith(ContentTypePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Unexpected message framing header; only Content-Length and Content-Type are allowed");
                }
            }

            if (contentLength == null)
            {
                throw new InvalidDataException("Content-Length header not found or invalid");
            }

            return contentLength.Value;
        }

        /// <summary>
        /// Rejects a buffer whose first bytes cannot begin a Content-Length or Content-Type header line.
        /// </summary>
        private static void ValidateHeaderPrefix(byte[] buffer, int offset, int count)
        {
            int length = Math.Min(count, ContentLengthPrefix.Length);
            bool matchesLength = true;
            bool matchesType = true;

            for (int i = 0; i < length; i++)
            {
                char actual = Char.ToLowerInvariant((char)buffer[offset + i]);
                if (matchesLength && i < ContentLengthPrefix.Length && Char.ToLowerInvariant(ContentLengthPrefix[i]) != actual) matchesLength = false;
                if (matchesType && i < ContentTypePrefix.Length && Char.ToLowerInvariant(ContentTypePrefix[i]) != actual) matchesType = false;
                if (!matchesLength && !matchesType)
                {
                    throw new InvalidDataException("Data does not begin with a Content-Length or Content-Type header; the connection does not speak LSP-style framing");
                }
            }
        }

        /// <summary>
        /// Writes a message with LSP-style framing to a stream.
        /// Supports multiple headers (Content-Length is required, Content-Type is optional).
        /// </summary>
        /// <param name="stream">The network stream to write to.</param>
        /// <param name="message">The message string (typically JSON) to send.</param>
        /// <param name="contentType">Optional Content-Type header value. If null, Content-Type header is omitted.</param>
        /// <param name="token">Cancellation token.</param>
        public static async Task WriteMessageAsync(Stream stream, string message, string? contentType = null, CancellationToken token = default)
        {
            // Convert message to UTF-8 bytes
            byte[] messageBytes = Encoding.UTF8.GetBytes(message);

            // Build headers (Content-Length is required, Content-Type is optional)
            string header = $"Content-Length: {messageBytes.Length}\r\n";
            if (!string.IsNullOrEmpty(contentType))
            {
                header += $"Content-Type: {contentType}\r\n";
            }
            header += "\r\n";

            byte[] headerBytes = Encoding.ASCII.GetBytes(header);

            // Write header
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length, token).ConfigureAwait(false);

            // Write body
            await stream.WriteAsync(messageBytes, 0, messageBytes.Length, token).ConfigureAwait(false);

            // Flush
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Creates a buffer for message reading operations.
        /// </summary>
        public static byte[] CreateBuffer()
        {
            return new byte[InitialBufferSize];
        }
    }
}
