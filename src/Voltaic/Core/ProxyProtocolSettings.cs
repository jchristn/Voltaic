namespace Voltaic.Core
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;

    /// <summary>
    /// Settings for accepting a PROXY protocol version 2 header at the start of a connection.
    /// </summary>
    /// <remarks>
    /// A load balancer that proxies TCP connections can send a PROXY protocol v2 header before the first byte of
    /// client data, carrying the original client's address. Accepting the header is off by default. When it is
    /// enabled, the header is honoured only on connections whose socket peer address is in <see cref="TrustedProxies"/>;
    /// a connection from any other address is treated as a direct client and its bytes are never inspected, so a
    /// client cannot claim another address. A trusted peer may still connect without a header (for example a health
    /// check); its socket address is used.
    /// </remarks>
    public class ProxyProtocolSettings
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets a value indicating whether a PROXY protocol v2 header is accepted from trusted peers.
        /// </summary>
        /// <value>True to accept the header; false (the default) to treat every connection as a direct client.</value>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Gets or sets the peer addresses whose PROXY protocol header is honoured: single addresses
        /// (<c>10.0.0.5</c>, <c>::1</c>) or CIDR ranges (<c>172.16.0.0/12</c>, <c>fd00::/8</c>).
        /// </summary>
        /// <value>The trusted addresses; empty (the default) trusts no peer.</value>
        public List<string> TrustedProxies
        {
            get { return _TrustedProxies; }
            set { _TrustedProxies = value ?? new List<string>(); }
        }

        /// <summary>
        /// Gets or sets the time, in milliseconds, allowed for the rest of a header to arrive once its first bytes
        /// have been read. A connection that does not complete its header in time is closed.
        /// </summary>
        /// <value>The timeout in milliseconds. Default 5000; minimum 100.</value>
        public int HeaderTimeoutMs
        {
            get { return _HeaderTimeoutMs; }
            set
            {
                if (value < 100) throw new ArgumentOutOfRangeException(nameof(HeaderTimeoutMs), "HeaderTimeoutMs must be at least 100.");
                _HeaderTimeoutMs = value;
            }
        }

        #endregion


        #region Private-Members

        private List<string> _TrustedProxies = new List<string>();
        private int _HeaderTimeoutMs = 5000;

        #endregion


        #region Public-Methods

        /// <summary>
        /// Determines whether a peer address is trusted to send a PROXY protocol header.
        /// </summary>
        /// <param name="address">The socket peer address.</param>
        /// <returns>True when the address matches an entry in <see cref="TrustedProxies"/>.</returns>
        public bool IsTrusted(IPAddress? address)
        {
            if (address == null) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

            foreach (string entry in _TrustedProxies)
            {
                if (IpAddressRange.TryParse(entry)?.Contains(address) == true) return true;
            }

            return false;
        }

        #endregion
    }
}
