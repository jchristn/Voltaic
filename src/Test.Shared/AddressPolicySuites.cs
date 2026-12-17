namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;
    using Voltaic.Core;
    using Voltaic.Mcp;

    /// <summary>
    /// <see cref="OutboundAddressPolicy"/>: which addresses it refuses, and that the check covers the address really used.
    /// </summary>
    public static class AddressPolicySuites
    {
        private static readonly string[] _Public = { "1.1.1.1", "8.8.8.8", "172.32.0.1", "100.128.0.1", "2606:4700:4700::1111", "::ffff:8.8.8.8", "64:ff9b::8.8.8.8", "2002:0808:0808::1" };

        private static readonly string[] _Special =
        {
            "0.0.0.0", "10.1.2.3", "100.64.0.1", "127.0.0.1", "127.9.9.9", "169.254.169.254", "172.16.0.1", "172.31.255.255", "192.0.0.1", "192.0.2.1", "192.88.99.1", "192.168.1.1",
            "198.18.0.1", "198.51.100.1", "203.0.113.1", "224.0.0.1", "240.0.0.1", "255.255.255.255", "::", "::1", "::127.0.0.1", "::ffff:127.0.0.1", "::ffff:169.254.169.254",
            "64:ff9b::10.0.0.1", "64:ff9b:1::1", "2002:7f00:0001::1", "2002:a00:1::", "2001:0:7f00:1::1", "2001:db8::1", "3fff::1", "fc00::1", "fd12:3456::1", "fe80::1", "fec0::1", "ff02::1", "100::1"
        };

        /// <summary>
        /// Cases.
        /// </summary>
        public static TestSuiteDescriptor Cases()
        {
            const string suiteId = "Security.AddressPolicy";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(suiteId, "Addresses", "Public addresses are allowed and every special one is refused, also inside IPv6", AddressesAsync),
                Case(suiteId, "Edges", "Each refused range starts and ends where the registry says", EdgesAsync),
                Case(suiteId, "AllowAndBlock", "Block wins over Allow, and Allow wins over the defaults, with addresses and ranges", AllowAndBlockAsync),
                Case(suiteId, "Urls", "URLs are checked for scheme, user information, localhost, and literal addresses in any spelling", UrlsAsync),
                Case(suiteId, "ResolvedAddress", "A public-looking name that resolves to a refused address is not connected to", ResolvedAsync),
                Case(suiteId, "MixedAnswers", "Of several resolved addresses only allowed ones are tried", MixedAsync),
                Case(suiteId, "Redirects", "A redirect is returned, not followed", RedirectAsync),
                Case(suiteId, "McpClients", "McpHttpClient on the handler refuses a private server and works with an allowed one", McpClientAsync)
            };
            return new TestSuiteDescriptor(suiteId, "Outbound address policy", cases);
        }

        private static Task AddressesAsync(CancellationToken ct)
        {
            OutboundAddressPolicy policy = new OutboundAddressPolicy();
            foreach (string address in _Public) TestAssert.True(policy.IsAllowed(IPAddress.Parse(address)), address + " is public.");
            foreach (string address in _Special) TestAssert.False(policy.IsAllowed(IPAddress.Parse(address)), address + " is refused.");
            policy.AllowPublicAddresses = false;
            foreach (string address in _Public) TestAssert.False(policy.IsAllowed(IPAddress.Parse(address)), address + " is refused without public addresses.");
            return Task.CompletedTask;
        }

        private static Task EdgesAsync(CancellationToken ct)
        {
            // The address before the range, its first and last one, and the one after it; "-" where the neighbor is refused too.
            string[] ranges =
            {
                "- 0.0.0.0 0.255.255.255 1.0.0.0", "9.255.255.255 10.0.0.0 10.255.255.255 11.0.0.0", "100.63.255.255 100.64.0.0 100.127.255.255 100.128.0.0",
                "126.255.255.255 127.0.0.0 127.255.255.255 128.0.0.0", "169.253.255.255 169.254.0.0 169.254.255.255 169.255.0.0", "172.15.255.255 172.16.0.0 172.31.255.255 172.32.0.0",
                "191.255.255.255 192.0.0.0 192.0.0.255 192.0.1.0", "192.0.1.255 192.0.2.0 192.0.2.255 192.0.3.0", "192.88.98.255 192.88.99.0 192.88.99.255 192.88.100.0",
                "192.167.255.255 192.168.0.0 192.168.255.255 192.169.0.0", "198.17.255.255 198.18.0.0 198.19.255.255 198.20.0.0", "198.51.99.255 198.51.100.0 198.51.100.255 198.51.101.0",
                "203.0.112.255 203.0.113.0 203.0.113.255 203.0.114.0", "223.255.255.255 224.0.0.0 255.255.255.255 -", "- 2001:100:: 2001:1ff:ffff:ffff:ffff:ffff:ffff:ffff 2001:200::",
                "2001:db7:ffff:ffff:ffff:ffff:ffff:ffff 2001:db8:: 2001:db8:ffff:ffff:ffff:ffff:ffff:ffff 2001:db9::", "3ffe:ffff:ffff:ffff:ffff:ffff:ffff:ffff 3fff:: 3fff:fff:ffff:ffff:ffff:ffff:ffff:ffff 3fff:1000::",
                "3fff:ffff:ffff:ffff:ffff:ffff:ffff:ffff 4000:: ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff -"
            };
            OutboundAddressPolicy policy = new OutboundAddressPolicy();
            foreach (string range in ranges)
            {
                string[] edges = range.Split(' ');
                TestAssert.False(policy.IsAllowed(IPAddress.Parse(edges[1])) || policy.IsAllowed(IPAddress.Parse(edges[2])), range + ": the range is refused.");
                foreach (string neighbor in new[] { edges[0], edges[3] })
                {
                    if (neighbor != "-") TestAssert.True(policy.IsAllowed(IPAddress.Parse(neighbor)), neighbor + " is public.");
                }
            }

            return Task.CompletedTask;
        }

        private static Task AllowAndBlockAsync(CancellationToken ct)
        {
            OutboundAddressPolicy policy = new OutboundAddressPolicy { AllowPublicAddresses = false }.Allow("10.0.0.0/8").Allow("fd00::/8").Allow("1.1.1.1").Block("10.9.0.0/16");
            TestAssert.True(policy.IsAllowed(IPAddress.Parse("10.1.1.1")) && policy.IsAllowed(IPAddress.Parse("fd00::1")) && policy.IsAllowed(IPAddress.Parse("1.1.1.1")), "Allowed ranges are.");
            TestAssert.True(policy.IsAllowed(IPAddress.Parse("::ffff:10.1.1.1")), "Also in mapped form.");
            TestAssert.False(policy.IsAllowed(IPAddress.Parse("10.9.1.1")) || policy.IsAllowed(IPAddress.Parse("::ffff:10.9.1.1")) || policy.IsAllowed(IPAddress.Parse("1.1.1.2")), "Blocked and other ones are not.");
            foreach (string bad in new[] { "", "10.0.0.0/33", "fd00::/129", "host.example.com", "10.0.0.0/x" })
            {
                TestAssert.Throws<FormatException>(() => policy.Allow(bad), $"'{bad}' is refused.");
            }

            return Task.CompletedTask;
        }

        private static Task UrlsAsync(CancellationToken ct)
        {
            OutboundAddressPolicy policy = new OutboundAddressPolicy();
            foreach (string url in new[] { "https://example.com/x", "http://example.com:8080", "wss://example.com", "https://8.8.8.8/" })
            {
                TestAssert.True(policy.IsAllowed(new Uri(url), out string? reason) && reason == null, $"{url}: {reason}");
            }

            string[] refused = { "ftp://example.com", "file:///etc/passwd", "http://user:pw@example.com", "http://localhost", "http://LOCALHOST.", "http://a.localhost", "http://127.0.0.1", "http://2130706433", "http://0x7f.1", "http://0177.0.0.1", "http://[::1]", "http://[::ffff:127.0.0.1]", "http://169.254.169.254/latest" };
            foreach (string url in refused) TestAssert.True(!policy.IsAllowed(new Uri(url), out string? reason) && reason != null, url + " is refused.");
            TestAssert.False(policy.IsAllowed(new Uri("/relative", UriKind.Relative), out string? _), "A relative URL is refused.");
            policy.RequireHttps = true;
            TestAssert.False(policy.IsAllowed(new Uri("http://example.com"), out string? _), "http is refused when https is required.");
            TestAssert.True(policy.IsAllowed(new Uri("https://example.com"), out string? _), "https is not.");
            TestAssert.True(new OutboundAddressPolicy().Allow("127.0.0.1").IsAllowed(new Uri("http://localhost"), out string? _), "localhost is allowed with a loopback address.");
            return Task.CompletedTask;
        }

        private static async Task ResolvedAsync(CancellationToken ct)
        {
            using WebhookReceiver receiver = new WebhookReceiver();
            OutboundAddressPolicy policy = new OutboundAddressPolicy();
            OutboundResolver.Use(policy, IPAddress.Loopback);
            using HttpClient client = new HttpClient(policy.CreateHandler());
            Exception? failure = null;
            try
            {
                await client.GetAsync($"http://public.example.com:{receiver.Port}/", ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                failure = ex;
            }

            TestAssert.True(OutboundAddressPolicy.IsRefusal(failure), "The connection is refused: " + failure);
            TestAssert.Equal("public.example.com", ((OutboundAddressException)failure!.InnerException!).Host);
            TestAssert.False(failure.ToString().Contains("127.0.0.1", StringComparison.Ordinal), "The message does not show the address.");
            TestAssert.False(OutboundAddressPolicy.IsRefusal(new HttpRequestException("x")) || OutboundAddressPolicy.IsRefusal(null), "Other failures are no refusal.");
            TestAssert.Equal(0, receiver.Requests.Count);
        }

        private static async Task MixedAsync(CancellationToken ct)
        {
            using WebhookReceiver receiver = new WebhookReceiver();
            OutboundAddressPolicy policy = new OutboundAddressPolicy().Allow("127.0.0.1").Allow("::1");
            OutboundResolver.Use(policy, IPAddress.Parse("10.255.255.1"), IPAddress.IPv6Loopback, IPAddress.Loopback);
            using HttpClient client = new HttpClient(policy.CreateHandler());
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, $"http://mixed.example.com:{receiver.Port}/");
            request.Headers.Host = "localhost:" + receiver.Port;
            using HttpResponseMessage response = await client.SendAsync(request, ct).WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.OK, response.StatusCode, "The refused address is skipped.");
        }

        private static async Task RedirectAsync(CancellationToken ct)
        {
            using WebhookReceiver receiver = new WebhookReceiver();
            receiver.EnqueueStatus(302);
            using HttpClient client = new HttpClient(new OutboundAddressPolicy().Allow("127.0.0.1").Allow("::1").CreateHandler());
            using HttpResponseMessage response = await client.GetAsync(receiver.Url, ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.Found, response.StatusCode);
            TestAssert.Equal(1, receiver.Requests.Count);
        }

        private static async Task McpClientAsync(CancellationToken ct)
        {
            int port = TestPorts.GetFreePort();
            using McpHttpServer server = new McpHttpServer("localhost", port);
            _ = server.StartAsync(ct);
            using McpHttpClient refused = new McpHttpClient(new OutboundAddressPolicy().CreateHandler());
            bool connected = false;
            try
            {
                connected = await refused.ConnectStreamableAsync($"http://localhost:{port}", "/mcp", ct).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
            }

            TestAssert.False(connected, "The default policy refuses loopback.");
            using McpHttpClient allowed = new McpHttpClient(new OutboundAddressPolicy().Allow("127.0.0.1").Allow("::1").CreateHandler());
            TestAssert.True(await allowed.ConnectStreamableAsync($"http://localhost:{port}", "/mcp", ct).ConfigureAwait(false), "An allowed address works.");
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "address-policy" });
        }
    }
}
