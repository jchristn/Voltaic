namespace Voltaic.Core
{
    /// <summary>
    /// The command carried by a PROXY protocol v2 header.
    /// </summary>
    public enum ProxyProtocolCommandEnum
    {
        /// <summary>
        /// The connection was opened by the proxy itself (for example a health check); the socket's own addresses apply.
        /// </summary>
        Local = 0,

        /// <summary>
        /// The connection was relayed on behalf of a client; the header carries the client's addresses.
        /// </summary>
        Proxy = 1
    }
}
