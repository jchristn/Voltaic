namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;
    using Voltaic.A2A;
    using Voltaic.Core;
    using Voltaic.Mcp;

    /// <summary>
    /// A server that cannot listen says so: <c>StartAsync</c> throws instead of returning as if the server had run and stopped.
    /// </summary>
    public static class ServerStartSuites
    {
        /// <summary>
        /// Cases.
        /// </summary>
        public static TestSuiteDescriptor Cases()
        {
            const string suiteId = "Server.Start";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(suiteId, "McpHttp", "McpHttpServer.StartAsync throws when the port is taken, then works once it is free", ct => TakenPortAsync(port => new McpHttpServer("127.0.0.1", port), (server, token) => server.StartAsync(token), ct)),
                Case(suiteId, "McpWebSocket", "McpWebsocketsServer.StartAsync throws when the port is taken, then works once it is free", ct => TakenPortAsync(port => new McpWebsocketsServer("127.0.0.1", port), (server, token) => server.StartAsync(token), ct)),
                Case(suiteId, "McpTcp", "McpTcpServer.StartAsync throws when the port is taken, then works once it is free", ct => TakenPortAsync(port => new McpTcpServer(IPAddress.Loopback, port), (server, token) => server.StartAsync(token), ct)),
                Case(suiteId, "JsonRpc", "JsonRpcServer.StartAsync throws when the port is taken, then works once it is free", ct => TakenPortAsync(port => new JsonRpcServer(IPAddress.Loopback, port), (server, token) => server.StartAsync(token), ct)),
                Case(suiteId, "A2AHttp", "A2AHttpServer.StartAsync throws when the port is taken", A2ATakenPortAsync),
                Case(suiteId, "SecondStart", "Starting a running HTTP or WebSocket server again throws and leaves it running", SecondStartAsync)
            };
            return new TestSuiteDescriptor(suiteId, "Servers report a failed start", cases);
        }

        private static async Task TakenPortAsync<TServer>(Func<int, TServer> create, Func<TServer, CancellationToken, Task> start, CancellationToken ct)
            where TServer : IDisposable
        {
            int port = TestPorts.GetFreePort();
            TcpListener other = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            other.Start();
            using TServer server = create(port);
            bool failed = false;
            try
            {
                await start(server, ct).WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException || ex is SocketException)
            {
                failed = true;
            }

            other.Stop();
            TestAssert.True(failed, "StartAsync must throw when the port is taken.");

            Task running = start(server, ct);
            using TcpClient client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, ct).ConfigureAwait(false);
            TestAssert.False(running.IsCompleted, "The server runs once the port is free.");
        }

        private static async Task A2ATakenPortAsync(CancellationToken ct)
        {
            int port = TestPorts.GetFreePort();
            TcpListener other = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            other.Start();
            using A2AHttpServer server = new A2AHttpServer("127.0.0.1", port, A2ABindingFixture.CreateCard("http://localhost"));
            await TestAssert.ThrowsAsync<HttpListenerException>(() => server.StartAsync(ct), "The port is taken.").ConfigureAwait(false);
            other.Stop();
            await server.StartAsync(ct).ConfigureAwait(false);
        }

        private static async Task SecondStartAsync(CancellationToken ct)
        {
            int port = TestPorts.GetFreePort();
            using McpHttpServer http = new McpHttpServer("127.0.0.1", port);
            Task first = http.StartAsync(ct);
            await TestAssert.ThrowsAsync<InvalidOperationException>(() => http.StartAsync(ct), "A running HTTP server cannot be started.").ConfigureAwait(false);
            using McpHttpClient client = new McpHttpClient();
            TestAssert.True(await client.ConnectStreamableAsync($"http://127.0.0.1:{port}", "/mcp", ct).ConfigureAwait(false), "The server still answers.");
            TestAssert.False(first.IsCompleted, "The first start still runs.");

            using McpWebsocketsServer sockets = new McpWebsocketsServer("127.0.0.1", TestPorts.GetFreePort());
            Task running = sockets.StartAsync(ct);
            await TestAssert.ThrowsAsync<InvalidOperationException>(() => sockets.StartAsync(ct), "A running WebSocket server cannot be started.").ConfigureAwait(false);
            TestAssert.False(running.IsCompleted, "The first start still runs.");
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "server-start" });
        }
    }
}
