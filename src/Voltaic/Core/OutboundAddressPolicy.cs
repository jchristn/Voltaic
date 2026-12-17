namespace Voltaic.Core
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Decides which addresses an application may connect to when someone else supplied the URL: a webhook, an agent or tool
    /// server from a registry, a key set. It protects against server-side request forgery (SSRF), including host names that
    /// resolve to an internal address and names that change their answer between the check and the connection (DNS rebinding).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The default allows public unicast addresses only. These IPv4 ranges are refused: <c>0.0.0.0/8</c>,
    /// <c>10.0.0.0/8</c>, <c>100.64.0.0/10</c>, <c>127.0.0.0/8</c>, <c>169.254.0.0/16</c>, <c>172.16.0.0/12</c>,
    /// <c>192.0.0.0/24</c>, <c>192.0.2.0/24</c>, <c>192.88.99.0/24</c>, <c>192.168.0.0/16</c>, <c>198.18.0.0/15</c>,
    /// <c>198.51.100.0/24</c>, <c>203.0.113.0/24</c>, <c>224.0.0.0/4</c>, and <c>240.0.0.0/4</c>. For IPv6, only
    /// <c>2000::/3</c> is public, without <c>2001::/23</c>, <c>2001:db8::/32</c>, and <c>3fff::/20</c>. That leaves out
    /// loopback, link-local, unique local, and multicast addresses.
    /// </para>
    /// <para>
    /// An IPv6 address that carries an IPv4 address is judged by the IPv4 address: IPv4-mapped (<c>::ffff:0:0/96</c>),
    /// IPv4-compatible (<c>::/96</c>), NAT64 (<c>64:ff9b::/96</c>), 6to4 (<c>2002::/16</c>), and Teredo (<c>2001::/32</c>,
    /// where the server and the client address must both be allowed).
    /// </para>
    /// <para>
    /// <see cref="Allow"/> adds networks, <see cref="Block"/> removes them, and a blocked network wins over an allowed one.
    /// The instance can be shared, and changes apply to handlers that were already created. Thread-safe.
    /// </para>
    /// </remarks>
    public sealed class OutboundAddressPolicy
    {
        private static readonly IpAddressRange[] _Special = new[]
        {
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24",
            "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24",
            "224.0.0.0/4", "240.0.0.0/4", "2001::/23", "2001:db8::/32", "3fff::/20"
        }.Select(IpAddressRange.Parse).ToArray();

        private static readonly IpAddressRange _GlobalIpv6 = IpAddressRange.Parse("2000::/3");
        private static readonly IpAddressRange _Compatible = IpAddressRange.Parse("::/96");
        private static readonly IpAddressRange _Nat64 = IpAddressRange.Parse("64:ff9b::/96");
        private static readonly IpAddressRange _SixToFour = IpAddressRange.Parse("2002::/16");
        private static readonly IpAddressRange _Teredo = IpAddressRange.Parse("2001::/32");

        private readonly object _Lock = new object();
        private volatile IpAddressRange[] _Allowed = Array.Empty<IpAddressRange>();
        private volatile IpAddressRange[] _Blocked = Array.Empty<IpAddressRange>();

        /// <summary>
        /// Gets or sets whether public unicast addresses are allowed. Default is true. Set it to false to allow only the
        /// networks added with <see cref="Allow"/>.
        /// </summary>
        public bool AllowPublicAddresses { get; set; } = true;

        /// <summary>
        /// Gets or sets whether only <c>https</c> and <c>wss</c> URLs are allowed. Default is false, which also allows
        /// <c>http</c> and <c>ws</c>.
        /// </summary>
        public bool RequireHttps { get; set; }

        // How host names are resolved. Replaced by tests.
        internal Func<string, CancellationToken, Task<IPAddress[]>> Resolver { get; set; } = (host, token) => Dns.GetHostAddressesAsync(host, token);

        /// <summary>
        /// Allows a network that the default refuses, for example your own private range.
        /// </summary>
        /// <param name="network">An address (<c>10.0.0.5</c>, <c>::1</c>) or a CIDR range (<c>10.1.0.0/16</c>, <c>fd00::/8</c>).</param>
        /// <returns>This policy, so calls can be chained.</returns>
        /// <exception cref="FormatException">Thrown when <paramref name="network"/> is not an address or a CIDR range.</exception>
        public OutboundAddressPolicy Allow(string network)
        {
            IpAddressRange range = IpAddressRange.Parse(network);
            lock (_Lock) _Allowed = _Allowed.Append(range).ToArray();
            return this;
        }

        /// <summary>
        /// Refuses a network, even when it is public or allowed with <see cref="Allow"/>.
        /// </summary>
        /// <param name="network">An address (<c>198.41.0.4</c>) or a CIDR range (<c>10.1.2.0/24</c>).</param>
        /// <returns>This policy, so calls can be chained.</returns>
        /// <exception cref="FormatException">Thrown when <paramref name="network"/> is not an address or a CIDR range.</exception>
        public OutboundAddressPolicy Block(string network)
        {
            IpAddressRange range = IpAddressRange.Parse(network);
            lock (_Lock) _Blocked = _Blocked.Append(range).ToArray();
            return this;
        }

        /// <summary>
        /// Returns whether the policy allows connections to an address.
        /// </summary>
        /// <param name="address">The address. Must not be null.</param>
        /// <returns>True when it is allowed.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="address"/> is null.</exception>
        public bool IsAllowed(IPAddress address)
        {
            if (address == null) throw new ArgumentNullException(nameof(address));
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (_Blocked.Any(range => range.Contains(address))) return false;
            if (_Allowed.Any(range => range.Contains(address))) return true;

            IPAddress[] embedded = Embedded(address);
            if (embedded.Length > 0) return embedded.All(IsAllowed);
            if (!AllowPublicAddresses || _Special.Any(range => range.Contains(address))) return false;
            return address.AddressFamily == AddressFamily.InterNetwork || _GlobalIpv6.Contains(address);
        }

        /// <summary>
        /// Returns whether the policy allows a URL, as far as that can be told without resolving its host name: it must be
        /// absolute, use an allowed scheme, carry no user information, and not name <c>localhost</c> or an address that is
        /// refused. A host name that passes may still resolve to a refused address, so connect through
        /// <see cref="CreateHandler"/> as well.
        /// </summary>
        /// <param name="uri">The URL. Must not be null.</param>
        /// <param name="reason">Why the URL is refused, or null when it is allowed. It does not repeat the URL.</param>
        /// <returns>True when the URL is allowed.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="uri"/> is null.</exception>
        public bool IsAllowed(Uri uri, out string? reason)
        {
            if (uri == null) throw new ArgumentNullException(nameof(uri));
            reason = Refuse(uri);
            return reason == null;
        }

        /// <summary>
        /// Creates an HTTP handler that enforces the policy. It resolves each host name itself and connects to the address it
        /// checked; when a name has several addresses, the refused ones are skipped. Redirects are not followed and no proxy is
        /// used, because either would move the connection out of the policy's reach. Use it with <see cref="HttpClient"/>, the
        /// MCP clients that take a handler, and the A2A clients.
        /// </summary>
        /// <returns>A new handler, which the caller owns. Other settings may be changed; replacing its <see cref="SocketsHttpHandler.ConnectCallback"/> or turning on redirects or a proxy disables the protection.</returns>
        public SocketsHttpHandler CreateHandler()
        {
            return new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectCallback = (context, token) => ConnectAsync(context, true, token)
            };
        }

        /// <summary>
        /// Returns whether an exception, or one inside it, is a refusal by an <see cref="OutboundAddressPolicy"/> rather than a
        /// network failure.
        /// </summary>
        /// <param name="exception">The exception. Null returns false.</param>
        /// <returns>True for a refusal.</returns>
        public static bool IsRefusal(Exception? exception)
        {
            for (Exception? current = exception; current != null; current = current.InnerException)
            {
                if (current is OutboundAddressException) return true;
            }

            return false;
        }

        // Resolves and connects here, so the address used is the one that was checked.
        internal async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, bool enforce, CancellationToken token)
        {
            string host = context.DnsEndPoint.Host;
            if (enforce && context.InitialRequestMessage.RequestUri != null)
            {
                string? reason = Refuse(context.InitialRequestMessage.RequestUri);
                if (reason != null) throw new OutboundAddressException(host, $"The connection to '{host}' was refused: {reason}");
            }

            IPAddress[] addresses = IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? literal) ? new[] { literal } : await Resolver(host, token).ConfigureAwait(false);
            List<IPAddress> candidates = addresses.Where(address => !enforce || IsAllowed(address)).ToList();
            if (candidates.Count == 0 && addresses.Length > 0)
            {
                throw new OutboundAddressException(host, $"The connection to '{host}' was refused: it resolves only to addresses that are not allowed.");
            }

            Exception? last = null;
            foreach (IPAddress address in candidates)
            {
                Socket socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (OperationCanceledException)
                {
                    socket.Dispose();
                    throw;
                }
                catch (Exception ex)
                {
                    socket.Dispose();
                    last = ex;
                }
            }

            throw new HttpRequestException($"Could not connect to '{host}'.", last);
        }

        private string? Refuse(Uri uri)
        {
            if (!uri.IsAbsoluteUri) return "The URL must be absolute.";
            bool secure = uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == "wss";
            if (RequireHttps && !secure) return "The URL must use https.";
            if (!secure && uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != "ws") return "The URL must use http or https.";
            if (!String.IsNullOrEmpty(uri.UserInfo)) return "The URL must not contain user information.";

            string host = uri.Host.TrimEnd('.');
            if (StringComparer.OrdinalIgnoreCase.Equals(host, "localhost") || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            {
                return IsAllowed(IPAddress.Loopback) || IsAllowed(IPAddress.IPv6Loopback) ? null : "The URL must not target localhost.";
            }

            return IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? address) && !IsAllowed(address)
                ? "The URL must not target a loopback, private, link-local, or other address that is not allowed."
                : null;
        }

        // The IPv4 addresses an IPv6 address stands for; empty when there are none.
        private static IPAddress[] Embedded(IPAddress address)
        {
            if (address.AddressFamily != AddressFamily.InterNetworkV6) return Array.Empty<IPAddress>();
            byte[] bytes = address.GetAddressBytes();
            if (_Nat64.Contains(address)) return new[] { Ipv4(bytes, 12, 0) };
            if (_SixToFour.Contains(address)) return new[] { Ipv4(bytes, 2, 0) };

            // A Teredo address holds the server's address as it is and the client's with every bit inverted.
            if (_Teredo.Contains(address)) return new[] { Ipv4(bytes, 4, 0), Ipv4(bytes, 12, 0xFF) };
            return _Compatible.Contains(address) ? new[] { Ipv4(bytes, 12, 0) } : Array.Empty<IPAddress>();
        }

        private static IPAddress Ipv4(byte[] bytes, int offset, int mask)
        {
            return new IPAddress(new[] { (byte)(bytes[offset] ^ mask), (byte)(bytes[offset + 1] ^ mask), (byte)(bytes[offset + 2] ^ mask), (byte)(bytes[offset + 3] ^ mask) });
        }
    }
}
