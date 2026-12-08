namespace Voltaic.Core
{
    using System;

    /// <summary>
    /// A type-length-value extension carried after the addresses in a PROXY protocol v2 header.
    /// </summary>
    public class ProxyProtocolTlv
    {

        #region Public-Members

        /// <summary>
        /// Gets the TLV type (for example <c>0x01</c> ALPN, <c>0x02</c> authority, <c>0xE0</c> to <c>0xEF</c> custom).
        /// </summary>
        /// <value>The type byte.</value>
        public byte Type { get; }

        /// <summary>
        /// Gets the TLV value.
        /// </summary>
        /// <value>The value bytes; never null.</value>
        public byte[] Value { get; }

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ProxyProtocolTlv"/> class.
        /// </summary>
        /// <param name="type">The TLV type.</param>
        /// <param name="value">The TLV value.</param>
        public ProxyProtocolTlv(byte type, byte[]? value)
        {
            Type = type;
            Value = value ?? Array.Empty<byte>();
        }

        #endregion

    }
}
