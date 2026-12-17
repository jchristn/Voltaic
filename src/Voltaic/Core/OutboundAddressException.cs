namespace Voltaic.Core
{
    using System;
    using System.Net.Http;

    /// <summary>
    /// Thrown when an <see cref="OutboundAddressPolicy"/> refuses a connection. <see cref="HttpClient"/> wraps exceptions raised
    /// while it connects, so this one is usually an inner exception; <see cref="OutboundAddressPolicy.IsRefusal"/> finds it.
    /// </summary>
    public sealed class OutboundAddressException : HttpRequestException
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="OutboundAddressException"/> class.
        /// </summary>
        /// <param name="host">The host name or address that was refused.</param>
        /// <param name="message">Why it was refused.</param>
        public OutboundAddressException(string host, string message)
            : base(message)
        {
            Host = host ?? String.Empty;
        }

        /// <summary>
        /// Gets the host name or address that was refused. Never null.
        /// </summary>
        public string Host { get; }
    }
}
