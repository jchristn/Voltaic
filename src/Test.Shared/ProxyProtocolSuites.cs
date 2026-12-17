namespace Test.Shared
{
    using System.Diagnostics;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using Touchstone.Core;
    using Voltaic.Core;
    using Voltaic.Mcp;

    /// <summary>
    /// PROXY protocol v2 on the TCP servers (<see cref="JsonRpcServer"/> and <see cref="McpTcpServer"/>): header
    /// parsing, trusted peer matching, and a header honoured only when enabled and only from a trusted peer.
    /// </summary>
    public static class ProxyProtocolSuites
    {
        private const string SuiteId = "ProxyProtocol";
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
        private static readonly IPEndPoint Client4 = new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567);
        private static readonly IPEndPoint Proxy4 = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 8004);

        /// <summary>
        /// Builds the PROXY protocol suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Cases()
        {
            return new TestSuiteDescriptor(
                SuiteId,
                "PROXY protocol v2 on TCP servers",
                new List<TestCaseDescriptor>
                {
                    Case("ParseTcp4", "Parses a TCP4 header with a custom TLV", _ =>
                    {
                        ProxyProtocolHeader header = ProxyProtocolReader.Parse(Header(1, Client4, Proxy4, new ProxyProtocolTlv(0xE0, Encoding.ASCII.GetBytes("pepperx-mcp-tcp"))));
                        TestAssert.Equal(ProxyProtocolCommandEnum.Proxy, header.Command);
                        TestAssert.Equal("203.0.113.7:4567", header.SourceEndPoint?.ToString());
                        TestAssert.Equal("10.0.0.1:8004", header.DestinationEndPoint?.ToString());
                        TestAssert.Equal("pepperx-mcp-tcp", Encoding.ASCII.GetString(header.FindTlv(0xE0)!.Value));
                        return Task.CompletedTask;
                    }),

                    Case("ParseTcp6AndLocal", "Parses a TCP6 header; a LOCAL header carries no client address", _ =>
                    {
                        ProxyProtocolHeader v6 = ProxyProtocolReader.Parse(Header(1, new IPEndPoint(IPAddress.Parse("2001:db8::7"), 50000), new IPEndPoint(IPAddress.Parse("2001:db8::1"), 8004)));
                        TestAssert.Equal(IPAddress.Parse("2001:db8::7"), v6.SourceEndPoint?.Address);
                        ProxyProtocolHeader local = ProxyProtocolReader.Parse(Header(0, Client4, Proxy4));
                        TestAssert.Equal(ProxyProtocolCommandEnum.Local, local.Command);
                        TestAssert.Null(local.SourceEndPoint, "LOCAL has no source");
                        return Task.CompletedTask;
                    }),

                    Case("ParseRejectsMalformed", "Rejects a bad version, a bad command, a short address block, and a TLV overrun", _ =>
                    {
                        byte[] good = Header(1, Client4, Proxy4);
                        byte[] badVersion = (byte[])good.Clone();
                        badVersion[12] = 0x11;
                        TestAssert.Throws<ProxyProtocolException>(() => ProxyProtocolReader.Parse(badVersion), "bad version");
                        byte[] badCommand = (byte[])good.Clone();
                        badCommand[12] = 0x22;
                        TestAssert.Throws<ProxyProtocolException>(() => ProxyProtocolReader.Parse(badCommand), "bad command");
                        TestAssert.Throws<ProxyProtocolException>(() => ProxyProtocolReader.Parse(Fixed(0x21, 0x11, 4)), "short address block");
                        byte[] overrun = Fixed(0x21, 0x00, 4);
                        overrun[16] = 0xE0;
                        overrun[18] = 0x09;
                        TestAssert.Throws<ProxyProtocolException>(() => ProxyProtocolReader.Parse(overrun), "TLV overrun");
                        return Task.CompletedTask;
                    }),

                    Case("TrustedProxies", "Trusted peers match single addresses and CIDR ranges in both families", _ =>
                    {
                        ProxyProtocolSettings settings = new ProxyProtocolSettings();
                        TestAssert.False(settings.Enabled, "off by default");
                        TestAssert.False(settings.IsTrusted(IPAddress.Loopback), "an empty list trusts no one");
                        settings.TrustedProxies = new List<string> { "127.0.0.1", "172.16.0.0/12", "fd00::/8", "junk" };
                        TestAssert.True(settings.IsTrusted(IPAddress.Parse("::ffff:127.0.0.1")), "IPv4-mapped peers match IPv4 entries");
                        TestAssert.True(settings.IsTrusted(IPAddress.Parse("172.31.0.9")), "inside /12");
                        TestAssert.False(settings.IsTrusted(IPAddress.Parse("172.32.0.9")), "outside /12");
                        TestAssert.True(settings.IsTrusted(IPAddress.Parse("fd12::1")), "inside fd00::/8");
                        TestAssert.False(settings.IsTrusted(IPAddress.Parse("192.0.2.1")), "not listed");
                        return Task.CompletedTask;
                    }),

                    Case("ReaderStopsAtHeaderEnd", "The reader consumes the header and nothing after it, and passes other bytes through", async ct =>
                    {
                        byte[] payload = Encoding.ASCII.GetBytes("{\"jsonrpc\":\"2.0\"}\n");
                        using (MemoryStream stream = new MemoryStream(Header(1, Client4, Proxy4).Concat(payload).ToArray()))
                        {
                            ProxyProtocolReadResult result = await ProxyProtocolReader.ReadAsync(stream, 1000, ct).ConfigureAwait(false);
                            TestAssert.NotNull(result.Header, "header parsed");
                            TestAssert.Equal(0, result.Remaining.Length);
                            TestAssert.Equal(payload.Length, (int)(stream.Length - stream.Position));
                        }

                        using (MemoryStream stream = new MemoryStream(payload))
                        {
                            ProxyProtocolReadResult result = await ProxyProtocolReader.ReadAsync(stream, 1000, ct).ConfigureAwait(false);
                            TestAssert.Null(result.Header, "no header");
                            TestAssert.True(result.Remaining.Length > 0 && result.Remaining[0] == (byte)'{', "bytes passed through");
                        }
                    }),

                    Case("JsonRpcHonoursTrustedHeader", "JsonRpcServer: a trusted peer's header sets the client address; framed data after it is processed", async ct =>
                    {
                        await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartAsync(ct, server => Enable(server, "127.0.0.0/8")).ConfigureAwait(false);
                        Task<ClientConnection> connected = NextClientAsync(fixture.Server);
                        using TcpClient raw = await ConnectRawAsync(fixture.Port, ct).ConfigureAwait(false);
                        string body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}";
                        byte[] framed = Encoding.ASCII.GetBytes("Content-Length: " + body.Length + "\r\n\r\n" + body);
                        await raw.GetStream().WriteAsync(Header(1, Client4, Proxy4).Concat(framed).ToArray(), ct).ConfigureAwait(false);

                        string reply = await ReadSomeAsync(raw, ct).ConfigureAwait(false);
                        TestAssert.True(reply.Contains("pong"), "ping answered after the header: " + reply);
                        ClientConnection client = await WithTimeout(connected).ConfigureAwait(false);
                        TestAssert.Equal("203.0.113.7:4567", client.RemoteEndPoint?.ToString());
                        TestAssert.Equal("10.0.0.1:8004", client.ProxyHeader?.DestinationEndPoint?.ToString());
                    }),

                    Case("McpTcpHonoursTrustedHeader", "McpTcpServer: a header split across writes, then newline-framed initialize", async ct =>
                    {
                        await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartMcpTcpAsync(ct, server => Enable(server, "127.0.0.1")).ConfigureAwait(false);
                        Task<ClientConnection> connected = NextClientAsync(fixture.Server);
                        using TcpClient raw = await ConnectRawAsync(fixture.Port, ct).ConfigureAwait(false);
                        byte[] header = Header(1, new IPEndPoint(IPAddress.Parse("2001:db8::7"), 50000), new IPEndPoint(IPAddress.Parse("2001:db8::1"), 8004),
                            new ProxyProtocolTlv(0xE0, Encoding.ASCII.GetBytes("pepperx-mcp-tcp")));
                        NetworkStream stream = raw.GetStream();
                        await stream.WriteAsync(header.Take(7).ToArray(), ct).ConfigureAwait(false);
                        await Task.Delay(50, ct).ConfigureAwait(false);
                        await stream.WriteAsync(header.Skip(7).ToArray(), ct).ConfigureAwait(false);
                        string init = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"t\",\"version\":\"1\"}}}\n";
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(init), ct).ConfigureAwait(false);

                        string reply = await ReadSomeAsync(raw, ct).ConfigureAwait(false);
                        TestAssert.True(reply.Contains("protocolVersion"), "initialize answered: " + reply);
                        ClientConnection client = await WithTimeout(connected).ConfigureAwait(false);
                        TestAssert.Equal(IPAddress.Parse("2001:db8::7"), client.RemoteEndPoint?.Address);
                        TestAssert.Equal("pepperx-mcp-tcp", Encoding.ASCII.GetString(client.ProxyHeader!.FindTlv(0xE0)!.Value));
                    }),

                    Case("OffByDefault", "With default settings a header is not honoured", async ct =>
                    {
                        await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartMcpTcpAsync(ct).ConfigureAwait(false);
                        await CheckHeaderIgnoredAsync(fixture, ct).ConfigureAwait(false);
                    }),

                    Case("UntrustedPeerIgnored", "An untrusted peer's header is never honoured", async ct =>
                    {
                        await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartMcpTcpAsync(ct, server => Enable(server, "10.0.0.0/8")).ConfigureAwait(false);
                        await CheckHeaderIgnoredAsync(fixture, ct).ConfigureAwait(false);
                    }),

                    Case("TrustedWithoutHeader", "A trusted peer may connect without a header", async ct =>
                    {
                        await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartAsync(ct, server => Enable(server, "127.0.0.1")).ConfigureAwait(false);
                        Task<ClientConnection> connected = NextClientAsync(fixture.Server);
                        using JsonRpcClient client = await fixture.ConnectClientAsync(ct).ConfigureAwait(false);
                        TestAssert.Equal("pong", await client.CallAsync<string>("ping", token: ct).ConfigureAwait(false));
                        ClientConnection connection = await WithTimeout(connected).ConfigureAwait(false);
                        TestAssert.Equal(IPAddress.Loopback, connection.RemoteEndPoint?.Address);
                        TestAssert.Null(connection.ProxyHeader, "no header");
                    }),

                    Case("MalformedHeaderCloses", "A malformed header from a trusted peer closes the connection", async ct =>
                    {
                        await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartMcpTcpAsync(ct, server => Enable(server, "127.0.0.1")).ConfigureAwait(false);
                        int connects = 0;
                        fixture.Server.ClientConnected += (_, _) => Interlocked.Increment(ref connects);
                        using TcpClient raw = await ConnectRawAsync(fixture.Port, ct).ConfigureAwait(false);
                        byte[] header = Header(1, Client4, Proxy4);
                        header[12] = 0x11;
                        await raw.GetStream().WriteAsync(header, ct).ConfigureAwait(false);
                        await ExpectClosedAsync(raw, ct).ConfigureAwait(false);
                        TestAssert.Equal(0, Volatile.Read(ref connects));
                    }),

                    Case("IncompleteHeaderTimesOut", "An incomplete header times out and closes the connection", async ct =>
                    {
                        await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartMcpTcpAsync(ct, server =>
                        {
                            Enable(server, "127.0.0.1");
                            server.ProxyProtocol.HeaderTimeoutMs = 300;
                        }).ConfigureAwait(false);
                        using TcpClient raw = await ConnectRawAsync(fixture.Port, ct).ConfigureAwait(false);
                        await raw.GetStream().WriteAsync(Header(1, Client4, Proxy4).Take(20).ToArray(), ct).ConfigureAwait(false);
                        await ExpectClosedAsync(raw, ct).ConfigureAwait(false);
                    }),
                });
        }

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, caseId, displayName, body, new[] { "api", "tcp", "proxy-protocol" });
        }

        private static void Enable(JsonRpcServer server, params string[] trusted)
        {
            server.ProxyProtocol = new ProxyProtocolSettings { Enabled = true, TrustedProxies = trusted.ToList() };
        }

        private static Task<ClientConnection> NextClientAsync(JsonRpcServer server)
        {
            TaskCompletionSource<ClientConnection> source = new TaskCompletionSource<ClientConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.ClientConnected += (_, client) => source.TrySetResult(client);
            return source.Task;
        }

        private static async Task<T> WithTimeout<T>(Task<T> task)
        {
            Task finished = await Task.WhenAny(task, Task.Delay(Wait)).ConfigureAwait(false);
            TestAssert.True(finished == task, "timed out waiting");
            return await task.ConfigureAwait(false);
        }

        private static async Task<TcpClient> ConnectRawAsync(int port, CancellationToken token)
        {
            TcpClient raw = new TcpClient();
            await raw.ConnectAsync(IPAddress.Loopback, port, token).ConfigureAwait(false);
            return raw;
        }

        private static async Task<string> ReadSomeAsync(TcpClient raw, CancellationToken token)
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(Wait);
            byte[] buffer = new byte[8192];
            string text = String.Empty;

            // A framed reply is written as a header and a body, which may arrive in separate reads.
            while (!text.Contains("\"jsonrpc\"") || !text.TrimEnd().EndsWith("}", StringComparison.Ordinal))
            {
                int read = await raw.GetStream().ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                text += Encoding.UTF8.GetString(buffer, 0, read);
            }

            return text;
        }

        private static async Task ExpectClosedAsync(TcpClient raw, CancellationToken token)
        {
            Stopwatch watch = Stopwatch.StartNew();
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(Wait);
            int read;
            try
            {
                read = await raw.GetStream().ReadAsync(new byte[64], timeout.Token).ConfigureAwait(false);
            }
            catch (IOException)
            {
                read = 0;
            }

            TestAssert.Equal(0, read);
            TestAssert.True(watch.Elapsed < TimeSpan.FromSeconds(3), "closed promptly");
        }

        private static async Task CheckHeaderIgnoredAsync(TcpJsonRpcFixture fixture, CancellationToken token)
        {
            Task<ClientConnection> connected = NextClientAsync(fixture.Server);
            using TcpClient raw = await ConnectRawAsync(fixture.Port, token).ConfigureAwait(false);
            await raw.GetStream().WriteAsync(Header(1, Client4, Proxy4), token).ConfigureAwait(false);
            ClientConnection client = await WithTimeout(connected).ConfigureAwait(false);
            TestAssert.Equal(IPAddress.Loopback, client.RemoteEndPoint?.Address);
            TestAssert.Null(client.ProxyHeader, "header not honoured");
        }

        private static byte[] Header(int command, IPEndPoint source, IPEndPoint destination, params ProxyProtocolTlv[] tlvs)
        {
            bool v6 = source.AddressFamily == AddressFamily.InterNetworkV6;
            List<byte> body = new List<byte>();
            body.AddRange(source.Address.GetAddressBytes());
            body.AddRange(destination.Address.GetAddressBytes());
            body.Add((byte)(source.Port >> 8));
            body.Add((byte)(source.Port & 0xFF));
            body.Add((byte)(destination.Port >> 8));
            body.Add((byte)(destination.Port & 0xFF));
            foreach (ProxyProtocolTlv tlv in tlvs)
            {
                body.Add(tlv.Type);
                body.Add((byte)(tlv.Value.Length >> 8));
                body.Add((byte)(tlv.Value.Length & 0xFF));
                body.AddRange(tlv.Value);
            }

            byte[] header = Fixed((byte)(0x20 | command), (byte)(v6 ? 0x21 : 0x11), body.Count);
            body.CopyTo(header, 16);
            return header;
        }

        private static byte[] Fixed(byte versionCommand, byte family, int length)
        {
            byte[] header = new byte[16 + length];
            Buffer.BlockCopy(ProxyProtocolReader.Signature, 0, header, 0, 12);
            header[12] = versionCommand;
            header[13] = family;
            header[14] = (byte)(length >> 8);
            header[15] = (byte)(length & 0xFF);
            return header;
        }
    }
}
