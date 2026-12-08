namespace Voltaic.Core
{
    using System;

    /// <summary>
    /// The outcome of one <see cref="MessageFraming.ReadFrameAsync"/> call: the message read, if any, and the
    /// state of the read buffer to pass to the next call. Instances are immutable and safe to share across threads,
    /// but <see cref="Buffer"/> is the caller's working buffer and is not copied.
    /// </summary>
    public class MessageFrameReadResult
    {

        #region Public-Members

        /// <summary>
        /// Gets the complete message body, decoded as UTF-8.
        /// </summary>
        /// <value>
        /// The message, or null when no complete message is available yet (call again with the returned buffer state)
        /// or when the stream ended (<see cref="NewCount"/> is 0).
        /// </value>
        public string? Message { get; }

        /// <summary>
        /// Gets the read buffer to pass to the next call. It is the buffer passed in, or a larger replacement when a
        /// message did not fit.
        /// </summary>
        /// <value>The buffer; never null.</value>
        public byte[] Buffer { get; }

        /// <summary>
        /// Gets the offset of the first unprocessed byte in <see cref="Buffer"/>.
        /// </summary>
        /// <value>The offset; 0 or greater.</value>
        public int NewOffset { get; }

        /// <summary>
        /// Gets the number of unprocessed bytes in <see cref="Buffer"/>, starting at <see cref="NewOffset"/>.
        /// </summary>
        /// <value>The byte count; 0 or greater. 0 with a null <see cref="Message"/> means the stream ended.</value>
        public int NewCount { get; }

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="MessageFrameReadResult"/> class.
        /// </summary>
        /// <param name="message">The message body, or null when none was read.</param>
        /// <param name="buffer">The read buffer. Must not be null.</param>
        /// <param name="newOffset">The offset of the first unprocessed byte. Minimum 0.</param>
        /// <param name="newCount">The number of unprocessed bytes. Minimum 0.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="buffer"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="newOffset"/> or <paramref name="newCount"/> is negative.</exception>
        public MessageFrameReadResult(string? message, byte[] buffer, int newOffset, int newCount)
        {
            if (newOffset < 0) throw new ArgumentOutOfRangeException(nameof(newOffset), "The offset must be 0 or greater.");
            if (newCount < 0) throw new ArgumentOutOfRangeException(nameof(newCount), "The count must be 0 or greater.");

            Message = message;
            Buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
            NewOffset = newOffset;
            NewCount = newCount;
        }

        #endregion

    }
}
