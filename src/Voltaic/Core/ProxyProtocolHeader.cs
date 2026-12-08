namespace Voltaic.Core
{
    using System;
    using System.Collections.Generic;
    using System.Net;

    /// <summary>
    /// A parsed PROXY protocol v2 header.
    /// </summary>
    public class ProxyProtocolHeader
    {

        #region Public-Members

        /// <summary>
        /// Gets the header's command.
        /// </summary>
        /// <value><see cref="ProxyProtocolCommandEnum.Proxy"/> for a relayed client, <see cref="ProxyProtocolCommandEnum.Local"/> for the proxy's own connection.</value>
        public ProxyProtocolCommandEnum Command { get; }

        /// <summary>
        /// Gets the original client's address and port, or null when the header carries none
        /// (a <c>LOCAL</c> command, or an unspecified or UNIX address family).
        /// </summary>
        /// <value>The source endpoint.</value>
        public IPEndPoint? SourceEndPoint { get; }

        /// <summary>
        /// Gets the address and port the client connected to on the proxy, or null when the header carries none.
        /// </summary>
        /// <value>The destination endpoint.</value>
        public IPEndPoint? DestinationEndPoint { get; }

        /// <summary>
        /// Gets the TLV extensions that follow the addresses, in order.
        /// </summary>
        /// <value>The TLVs; never null.</value>
        public IReadOnlyList<ProxyProtocolTlv> Tlvs { get; }

        /// <summary>
        /// Gets the total header length in bytes, including the 16-byte fixed part.
        /// </summary>
        /// <value>The header length.</value>
        public int Length { get; }

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ProxyProtocolHeader"/> class.
        /// </summary>
        /// <param name="command">The command.</param>
        /// <param name="source">The source endpoint, or null.</param>
        /// <param name="destination">The destination endpoint, or null.</param>
        /// <param name="tlvs">The TLVs, or null for none.</param>
        /// <param name="length">The total header length in bytes.</param>
        public ProxyProtocolHeader(ProxyProtocolCommandEnum command, IPEndPoint? source, IPEndPoint? destination, IReadOnlyList<ProxyProtocolTlv>? tlvs, int length)
        {
            Command = command;
            SourceEndPoint = source;
            DestinationEndPoint = destination;
            Tlvs = tlvs ?? Array.Empty<ProxyProtocolTlv>();
            Length = length;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Finds the first TLV of a type.
        /// </summary>
        /// <param name="type">The TLV type.</param>
        /// <returns>The TLV, or null when the header has none of that type.</returns>
        public ProxyProtocolTlv? FindTlv(byte type)
        {
            foreach (ProxyProtocolTlv tlv in Tlvs)
            {
                if (tlv.Type == type) return tlv;
            }

            return null;
        }

        #endregion

    }
}
