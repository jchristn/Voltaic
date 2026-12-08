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
                if (Matches(entry, address)) return true;
            }

            return false;
        }

        #endregion


        #region Private-Methods

        private static bool Matches(string entry, IPAddress address)
        {
            if (String.IsNullOrWhiteSpace(entry)) return false;
            string text = entry.Trim();
            int prefix = -1;
            int slash = text.IndexOf('/');
            if (slash >= 0)
            {
                if (!Int32.TryParse(text.Substring(slash + 1), out prefix)) return false;
                text = text.Substring(0, slash);
            }

            if (!IPAddress.TryParse(text, out IPAddress? network)) return false;
            if (network.IsIPv4MappedToIPv6) network = network.MapToIPv4();
            if (network.AddressFamily != address.AddressFamily) return false;

            byte[] a = address.GetAddressBytes();
            byte[] n = network.GetAddressBytes();
            int bits = a.Length * 8;
            if (prefix < 0) prefix = bits;
            if (prefix > bits) return false;

            int full = prefix / 8;
            for (int i = 0; i < full; i++)
            {
                if (a[i] != n[i]) return false;
            }

            int rest = prefix % 8;
            if (rest == 0) return true;
            int mask = 0xFF << (8 - rest) & 0xFF;
            return (a[full] & mask) == (n[full] & mask);
        }

        #endregion

    }
}
