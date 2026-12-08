namespace Voltaic.Core
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Reads and parses a PROXY protocol version 2 header at the start of a connection.
    /// </summary>
    /// <remarks>
    /// The reader never consumes bytes past the end of a header. When the connection does not start with the v2
    /// signature, the bytes it read are returned in <see cref="ProxyProtocolReadResult.Remaining"/> so the caller can
    /// process them as protocol data. Version 1 (text) headers are not accepted.
    /// </remarks>
    public static class ProxyProtocolReader
    {

        #region Public-Members

        /// <summary>
        /// The 12-byte signature that starts every PROXY protocol v2 header.
        /// </summary>
        public static readonly byte[] Signature = new byte[] { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0A };

        /// <summary>
        /// The length of the fixed part of a v2 header: the signature, the version and command, the family, and the length.
        /// </summary>
        public const int FixedLength = 16;

        #endregion


        #region Public-Methods

        /// <summary>
        /// Reads the start of a connection and parses a PROXY protocol v2 header if one is present.
        /// </summary>
        /// <param name="stream">The connection stream.</param>
        /// <param name="headerTimeoutMs">The time allowed for the rest of a header once its first bytes have arrived.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The header, if any, and the bytes read that belong to the protocol.</returns>
        /// <exception cref="ProxyProtocolException">The connection started with a malformed, unsupported, or incomplete header.</exception>
        public static async Task<ProxyProtocolReadResult> ReadAsync(Stream stream, int headerTimeoutMs, CancellationToken token = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));

            byte[] fixedPart = new byte[FixedLength];

            // The first read waits as long as the connection is idle, as a read without PROXY support would.
            int read = await stream.ReadAsync(fixedPart, 0, FixedLength, token).ConfigureAwait(false);
            if (read == 0) return new ProxyProtocolReadResult(null, null, true);
            if (!SignaturePrefixMatches(fixedPart, read)) return new ProxyProtocolReadResult(null, Slice(fixedPart, read), false);

            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(headerTimeoutMs);
                try
                {
                    while (read < FixedLength)
                    {
                        int n = await stream.ReadAsync(fixedPart, read, FixedLength - read, timeout.Token).ConfigureAwait(false);
                        if (n == 0) throw new ProxyProtocolException("The connection closed inside a PROXY protocol header.");
                        read += n;
                        if (!SignaturePrefixMatches(fixedPart, read)) return new ProxyProtocolReadResult(null, Slice(fixedPart, read), false);
                    }

                    int length = (fixedPart[14] << 8) | fixedPart[15];
                    byte[] header = new byte[FixedLength + length];
                    Buffer.BlockCopy(fixedPart, 0, header, 0, FixedLength);
                    int offset = FixedLength;
                    while (offset < header.Length)
                    {
                        int n = await stream.ReadAsync(header, offset, header.Length - offset, timeout.Token).ConfigureAwait(false);
                        if (n == 0) throw new ProxyProtocolException("The connection closed inside a PROXY protocol header.");
                        offset += n;
                    }

                    return new ProxyProtocolReadResult(Parse(header), null, false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new ProxyProtocolException("The PROXY protocol header did not arrive within " + headerTimeoutMs + " ms.");
                }
            }
        }

        /// <summary>
        /// Parses a complete PROXY protocol v2 header.
        /// </summary>
        /// <param name="header">The header bytes, starting with the signature and ending at the declared length.</param>
        /// <returns>The parsed header.</returns>
        /// <exception cref="ProxyProtocolException">The bytes are not a valid v2 header.</exception>
        public static ProxyProtocolHeader Parse(byte[] header)
        {
            if (header == null) throw new ArgumentNullException(nameof(header));
            if (header.Length < FixedLength || !SignaturePrefixMatches(header, Signature.Length)) throw new ProxyProtocolException("The PROXY protocol v2 signature is missing.");

            int version = header[12] >> 4;
            if (version != 2) throw new ProxyProtocolException("Unsupported PROXY protocol version " + version + ".");

            int commandValue = header[12] & 0x0F;
            if (commandValue > 1) throw new ProxyProtocolException("Unsupported PROXY protocol command " + commandValue + ".");
            ProxyProtocolCommandEnum command = (ProxyProtocolCommandEnum)commandValue;

            int length = (header[14] << 8) | header[15];
            if (header.Length != FixedLength + length) throw new ProxyProtocolException("The PROXY protocol header length does not match its declared length.");

            int family = header[13] >> 4;
            int addressLength;
            switch (family)
            {
                case 0x0: addressLength = 0; break;     // AF_UNSPEC
                case 0x1: addressLength = 12; break;    // AF_INET
                case 0x2: addressLength = 36; break;    // AF_INET6
                case 0x3: addressLength = 216; break;   // AF_UNIX
                default: addressLength = length; break; // unknown: skip the whole block
            }

            if (length < addressLength) throw new ProxyProtocolException("The PROXY protocol header is too short for its address family.");

            IPEndPoint? source = null;
            IPEndPoint? destination = null;
            if (command == ProxyProtocolCommandEnum.Proxy && (family == 0x1 || family == 0x2))
            {
                int size = family == 0x1 ? 4 : 16;
                int at = FixedLength;
                IPAddress sourceAddress = new IPAddress(Slice(header, at, size));
                IPAddress destinationAddress = new IPAddress(Slice(header, at + size, size));
                int sourcePort = (header[at + size * 2] << 8) | header[at + size * 2 + 1];
                int destinationPort = (header[at + size * 2 + 2] << 8) | header[at + size * 2 + 3];
                source = new IPEndPoint(sourceAddress, sourcePort);
                destination = new IPEndPoint(destinationAddress, destinationPort);
            }

            List<ProxyProtocolTlv> tlvs = new List<ProxyProtocolTlv>();
            int position = FixedLength + addressLength;
            while (position + 3 <= header.Length)
            {
                byte type = header[position];
                int valueLength = (header[position + 1] << 8) | header[position + 2];
                if (position + 3 + valueLength > header.Length) throw new ProxyProtocolException("A PROXY protocol TLV runs past the end of the header.");
                tlvs.Add(new ProxyProtocolTlv(type, Slice(header, position + 3, valueLength)));
                position += 3 + valueLength;
            }

            if (position != header.Length) throw new ProxyProtocolException("The PROXY protocol header ends inside a TLV.");

            return new ProxyProtocolHeader(command, source, destination, tlvs, header.Length);
        }

        #endregion


        #region Private-Methods

        private static bool SignaturePrefixMatches(byte[] buffer, int count)
        {
            int n = Math.Min(count, Signature.Length);
            for (int i = 0; i < n; i++)
            {
                if (buffer[i] != Signature[i]) return false;
            }

            return true;
        }

        private static byte[] Slice(byte[] buffer, int count)
        {
            return Slice(buffer, 0, count);
        }

        private static byte[] Slice(byte[] buffer, int offset, int count)
        {
            byte[] result = new byte[count];
            Buffer.BlockCopy(buffer, offset, result, 0, count);
            return result;
        }

        #endregion

    }
}
