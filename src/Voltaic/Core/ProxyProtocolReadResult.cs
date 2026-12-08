namespace Voltaic.Core
{
    using System;

    /// <summary>
    /// The outcome of reading the start of a connection for a PROXY protocol v2 header.
    /// </summary>
    public class ProxyProtocolReadResult
    {

        #region Public-Members

        /// <summary>
        /// Gets the parsed header, or null when the connection did not start with one.
        /// </summary>
        /// <value>The header.</value>
        public ProxyProtocolHeader? Header { get; }

        /// <summary>
        /// Gets the bytes read from the connection that are not part of a header: protocol data the caller must
        /// process before reading more. Empty when a header was read (a header read never consumes data after it).
        /// </summary>
        /// <value>The leftover bytes; never null.</value>
        public byte[] Remaining { get; }

        /// <summary>
        /// Gets a value indicating whether the connection closed before sending anything.
        /// </summary>
        /// <value>True when the stream ended with no bytes read.</value>
        public bool Closed { get; }

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ProxyProtocolReadResult"/> class.
        /// </summary>
        /// <param name="header">The header, or null.</param>
        /// <param name="remaining">The leftover bytes, or null for none.</param>
        /// <param name="closed">Whether the stream ended before any byte arrived.</param>
        public ProxyProtocolReadResult(ProxyProtocolHeader? header, byte[]? remaining, bool closed)
        {
            Header = header;
            Remaining = remaining ?? Array.Empty<byte>();
            Closed = closed;
        }

        #endregion

    }
}
