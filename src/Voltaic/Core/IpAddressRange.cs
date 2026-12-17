namespace Voltaic.Core
{
    using System;
    using System.Globalization;
    using System.Net;

    /// <summary>
    /// An IP address or a CIDR range. IPv4-mapped IPv6 addresses are treated as IPv4. Host bits after the prefix are ignored.
    /// Immutable.
    /// </summary>
    internal sealed class IpAddressRange
    {
        private readonly byte[] _Network;
        private readonly int _Prefix;

        private IpAddressRange(byte[] network, int prefix)
        {
            _Network = network;
            _Prefix = prefix;
        }

        internal static IpAddressRange Parse(string text)
        {
            return TryParse(text) ?? throw new FormatException($"'{text}' is not an IP address or a CIDR range.");
        }

        internal static IpAddressRange? TryParse(string? text)
        {
            if (String.IsNullOrWhiteSpace(text)) return null;
            string address = text.Trim();
            int prefix = -1;
            int slash = address.IndexOf('/');
            if (slash >= 0)
            {
                if (!Int32.TryParse(address.Substring(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out prefix)) return null;
                address = address.Substring(0, slash);
            }

            if (!IPAddress.TryParse(address, out IPAddress? network)) return null;
            if (network.IsIPv4MappedToIPv6)
            {
                network = network.MapToIPv4();
                if (prefix > 32) prefix -= 96;
            }

            byte[] bytes = network.GetAddressBytes();
            int bits = bytes.Length * 8;
            if (prefix < 0) prefix = bits;
            return prefix > bits ? null : new IpAddressRange(bytes, prefix);
        }

        internal bool Contains(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            byte[] bytes = address.GetAddressBytes();
            if (bytes.Length != _Network.Length) return false;

            int full = _Prefix / 8;
            for (int i = 0; i < full; i++)
            {
                if (bytes[i] != _Network[i]) return false;
            }

            int rest = _Prefix % 8;
            if (rest == 0) return true;
            int mask = 0xFF << (8 - rest) & 0xFF;
            return (bytes[full] & mask) == (_Network[full] & mask);
        }
    }
}
