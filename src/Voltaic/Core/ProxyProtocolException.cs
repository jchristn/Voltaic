namespace Voltaic.Core
{
    using System;

    /// <summary>
    /// Thrown when a connection starts with a malformed or unsupported PROXY protocol header.
    /// </summary>
    public class ProxyProtocolException : Exception
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ProxyProtocolException"/> class.
        /// </summary>
        /// <param name="message">The reason the header was rejected.</param>
        public ProxyProtocolException(string message) : base(message)
        {
        }
    }
}
