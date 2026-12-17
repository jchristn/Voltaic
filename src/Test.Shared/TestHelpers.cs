namespace Test.Shared
{
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using Voltaic.Core;
    using Voltaic.Mcp;
    internal static class TestPorts
    {
        // Both loopback addresses must be free: HttpListener serves localhost on ::1 alone on macOS and Linux, so a port
        // that is free on 127.0.0.1 may belong to another process there, and a test would talk to that process.
        public static int GetFreePort()
        {
            for (int attempt = 0; attempt < 100; attempt++)
            {
                TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                try
                {
                    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                    if (!Socket.OSSupportsIPv6 || IsFree(IPAddress.IPv6Loopback, port)) return port;
                }
                finally
                {
                    listener.Stop();
                }
            }

            throw new InvalidOperationException("No port is free on both loopback addresses.");
        }

        private static bool IsFree(IPAddress address, int port)
        {
            TcpListener listener = new TcpListener(address, port);
            try
            {
                listener.Start();
                return true;
            }
            catch (SocketException ex)
            {
                // A machine without an IPv6 loopback address cannot have a conflict on it.
                return ex.SocketErrorCode == SocketError.AddressNotAvailable;
            }
            finally
            {
                listener.Stop();
            }
        }
    }

    internal static class TestJson
    {
        public static JsonProbe SerializeToElement(object value)
        {
            return JsonProbe.From(value);
        }

        public static JsonProbe ParseRoot(string json)
        {
            return JsonProbe.Parse(json);
        }

        public static bool ContainsProperty(object value, string propertyName)
        {
            return SerializeToElement(value).Has(propertyName);
        }

        public static string Serialize(object value)
        {
            return JsonSerializer.Serialize(value);
        }
    }

    internal sealed class HttpMcpTestServerFixture : IAsyncDisposable
    {
        private readonly CancellationTokenSource _TokenSource;
        private readonly Task _ServerTask;
        private readonly SemaphoreSlim _SessionLock = new SemaphoreSlim(1, 1);
        private string? _SharedSessionId;

        private HttpMcpTestServerFixture(McpHttpServer server, string hostname, int port, CancellationTokenSource tokenSource, Task serverTask)
        {
            Server = server;
            Hostname = hostname;
            Port = port;
            _TokenSource = tokenSource;
            _ServerTask = serverTask;
            Client = new HttpClient();
        }

        public McpHttpServer Server { get; }

        public string Hostname { get; }

        public int Port { get; }

        public HttpClient Client { get; }

        public string BaseUrl => $"http://{Hostname}:{Port}";

        public static async Task<HttpMcpTestServerFixture> StartAsync(
            CancellationToken token,
            Action<McpHttpServer>? configure = null,
            bool includeDiagnosticTools = false,
            string hostname = "localhost",
            string rpcPath = "/rpc",
            string eventsPath = "/events",
            string? mcpPath = "/mcp")
        {
            int port = TestPorts.GetFreePort();
            McpHttpServer server = new McpHttpServer(hostname, port, rpcPath, eventsPath, includeDiagnosticTools, mcpPath);
            server.ServerName = "Voltaic.Test";
            server.ServerVersion = "0.3.0-test";
            configure?.Invoke(server);

            CancellationTokenSource tokenSource = CancellationTokenSource.CreateLinkedTokenSource(token);
            // StartAsync starts the listener before its first await, so the probe below never hits a closed
            // port (a refused loopback connect costs ~500ms on Windows).
            Task serverTask = server.StartAsync(tokenSource.Token);

            HttpMcpTestServerFixture fixture = new HttpMcpTestServerFixture(server, hostname, port, tokenSource, serverTask);
            await fixture.WaitUntilReadyAsync(token).ConfigureAwait(false);
            return fixture;
        }

        /// <summary>
        /// Posts to the MCP endpoint. When <paramref name="sessionId"/> is null and the method needs a session
        /// (anything but initialize and ping), the fixture's shared session is used, opened with initialize on
        /// first use. Tests that exercise sessionless behavior call <see cref="PostJsonRpcAsync"/> directly.
        /// </summary>
        public async Task<RpcResult> PostMcpAsync(string method, object? parameters, object? id, string? sessionId, CancellationToken token)
        {
            if (sessionId == null && method != "initialize")
            {
                sessionId = await GetSharedSessionAsync(token).ConfigureAwait(false);
            }

            return await PostJsonRpcAsync("/mcp/", method, parameters, id, sessionId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Opens a session with initialize and returns its ID, or null when the server issued none
        /// (for example when authentication rejected the initialize).
        /// </summary>
        public async Task<string?> InitializeSessionAsync(CancellationToken token, string path = "/mcp/")
        {
            object parameters = new
            {
                protocolVersion = McpProtocol.LatestProtocolVersion,
                capabilities = new { },
                clientInfo = new { name = "Voltaic.Test", version = "1.0.0" }
            };

            RpcResult result = await PostJsonRpcAsync(path, "initialize", parameters, "fixture-initialize", null, token).ConfigureAwait(false);
            return result.SessionId;
        }

        private async Task<string?> GetSharedSessionAsync(CancellationToken token)
        {
            await _SessionLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_SharedSessionId == null || !Server.GetActiveSessions().Contains(_SharedSessionId))
                {
                    _SharedSessionId = await InitializeSessionAsync(token).ConfigureAwait(false);
                }

                return _SharedSessionId;
            }
            finally
            {
                _SessionLock.Release();
            }
        }

        public async Task<RpcResult> PostRpcAsync(string method, object? parameters, object? id, string? sessionId, CancellationToken token)
        {
            return await PostJsonRpcAsync("/rpc/", method, parameters, id, sessionId, token).ConfigureAwait(false);
        }

        public async Task<RpcResult> PostJsonRpcAsync(
            string path,
            string method,
            object? parameters,
            object? id,
            string? sessionId,
            CancellationToken token,
            bool addMcpAcceptHeaders = true)
        {
            JsonRpcRequest request = new JsonRpcRequest
            {
                Method = method,
                Params = parameters,
                Id = id
            };

            using HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}{path}")
            {
                Content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json")
            };

            if (addMcpAcceptHeaders)
            {
                message.Headers.Accept.ParseAdd("application/json");
                message.Headers.Accept.ParseAdd("text/event-stream");
            }

            if (!String.IsNullOrEmpty(sessionId))
            {
                message.Headers.Add(McpProtocol.SessionIdHeader, sessionId);
            }

            using HttpResponseMessage response = await Client.SendAsync(message, token).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            string? returnedSessionId = response.Headers.TryGetValues(McpProtocol.SessionIdHeader, out IEnumerable<string>? values)
                ? values.FirstOrDefault()
                : null;

            return new RpcResult(response.StatusCode, body, returnedSessionId, response.Content.Headers.ContentType?.MediaType);
        }

        public async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, CancellationToken token)
        {
            return await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            Server.Stop();
            _TokenSource.Cancel();
            Client.Dispose();

            await Task.WhenAny(_ServerTask, Task.Delay(1000)).ConfigureAwait(false);
            _TokenSource.Dispose();
            Server.Dispose();
        }

        private async Task WaitUntilReadyAsync(CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    // Any answer means the listener is up (an endpoint mounted at / answers the probe itself).
                    using HttpResponseMessage response = await Client.GetAsync($"{BaseUrl}/", token).ConfigureAwait(false);
                    return;
                }
                catch
                {
                }

                await Task.Delay(50, token).ConfigureAwait(false);
            }

            throw new TimeoutException("HTTP MCP test server did not become ready.");
        }
    }

    internal sealed record RpcResult(HttpStatusCode StatusCode, string Body, string? SessionId, string? ContentType)
    {
        public JsonProbe Root => TestJson.ParseRoot(Body);

        public JsonProbe Result => Root.Get("result");

        public JsonProbe Error => Root.Get("error");
    }

    internal sealed class TcpJsonRpcFixture : IAsyncDisposable
    {
        private readonly CancellationTokenSource _TokenSource;
        private readonly Task _ServerTask;

        private TcpJsonRpcFixture(JsonRpcServer server, int port, CancellationTokenSource tokenSource, Task serverTask)
        {
            Server = server;
            Port = port;
            _TokenSource = tokenSource;
            _ServerTask = serverTask;
        }

        public JsonRpcServer Server { get; }

        public int Port { get; }

        public static async Task<TcpJsonRpcFixture> StartAsync(
            CancellationToken token,
            Action<JsonRpcServer>? configure = null,
            bool includeDiagnosticMethods = true)
        {
            int port = TestPorts.GetFreePort();
            JsonRpcServer server = new JsonRpcServer(IPAddress.Loopback, port, includeDiagnosticMethods);
            configure?.Invoke(server);

            return await StartServerAsync(server, port, token).ConfigureAwait(false);
        }

        public static async Task<TcpJsonRpcFixture> StartMcpTcpAsync(
            CancellationToken token,
            Action<McpTcpServer>? configure = null,
            bool includeDiagnosticTools = false)
        {
            int port = TestPorts.GetFreePort();
            McpTcpServer server = new McpTcpServer(IPAddress.Loopback, port, includeDiagnosticTools);
            configure?.Invoke(server);

            return await StartServerAsync(server, port, token).ConfigureAwait(false);
        }

        private static async Task<TcpJsonRpcFixture> StartServerAsync(JsonRpcServer server, int port, CancellationToken token)
        {

            CancellationTokenSource tokenSource = CancellationTokenSource.CreateLinkedTokenSource(token);
            // StartAsync starts the listener before its first await, so the probe below never hits a closed
            // port (a refused loopback connect costs ~500ms on Windows).
            Task serverTask = server.StartAsync(tokenSource.Token);
            TcpJsonRpcFixture fixture = new TcpJsonRpcFixture(server, port, tokenSource, serverTask);
            await fixture.WaitUntilReadyAsync(token).ConfigureAwait(false);
            return fixture;
        }

        public async Task<JsonRpcClient> ConnectClientAsync(CancellationToken token, bool autoInitialize = true)
        {
            // An MCP server gets an MCP client, which performs the initialize handshake (unless the test sends it).
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                JsonRpcClient client = Server is McpTcpServer ? new McpTcpClient { AutoInitialize = autoInitialize } : new JsonRpcClient();
                if (await client.ConnectAsync("127.0.0.1", Port, token).ConfigureAwait(false))
                {
                    return client;
                }

                client.Dispose();
                await Task.Delay(50, token).ConfigureAwait(false);
            }

            throw new TimeoutException("TCP JSON-RPC client could not connect to test server.");
        }

        public async ValueTask DisposeAsync()
        {
            Server.Stop();
            _TokenSource.Cancel();
            await Task.WhenAny(_ServerTask, Task.Delay(1000)).ConfigureAwait(false);
            _TokenSource.Dispose();
            Server.Dispose();
        }

        private async Task WaitUntilReadyAsync(CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                using TcpClient probe = new TcpClient();
                try
                {
                    await probe.ConnectAsync(IPAddress.Loopback, Port, token).ConfigureAwait(false);
                    probe.Close();
                    while (DateTime.UtcNow < deadline && Server.GetConnectedClients().Count > 0)
                    {
                        await Task.Delay(10, token).ConfigureAwait(false);
                    }

                    return;
                }
                catch
                {
                    await Task.Delay(50, token).ConfigureAwait(false);
                }
            }

            throw new TimeoutException("TCP JSON-RPC test server did not become ready.");
        }
    }

    internal sealed class WebSocketMcpFixture : IAsyncDisposable
    {
        private readonly CancellationTokenSource _TokenSource;
        private readonly Task _ServerTask;

        private WebSocketMcpFixture(McpWebsocketsServer server, int port, CancellationTokenSource tokenSource, Task serverTask)
        {
            Server = server;
            Port = port;
            _TokenSource = tokenSource;
            _ServerTask = serverTask;
        }

        public McpWebsocketsServer Server { get; }

        public int Port { get; }

        public string Url => $"ws://localhost:{Port}/mcp/";

        public static async Task<WebSocketMcpFixture> StartAsync(
            CancellationToken token,
            Action<McpWebsocketsServer>? configure = null,
            bool includeDiagnosticTools = false)
        {
            int port = TestPorts.GetFreePort();
            McpWebsocketsServer server = new McpWebsocketsServer("localhost", port, "/mcp", includeDiagnosticTools);
            configure?.Invoke(server);

            CancellationTokenSource tokenSource = CancellationTokenSource.CreateLinkedTokenSource(token);
            // StartAsync starts the listener before its first await, so the probe below never hits a closed
            // port (a refused loopback connect costs ~500ms on Windows).
            Task serverTask = server.StartAsync(tokenSource.Token);
            WebSocketMcpFixture fixture = new WebSocketMcpFixture(server, port, tokenSource, serverTask);
            await Task.Delay(100, token).ConfigureAwait(false);
            return fixture;
        }

        public async Task<McpWebsocketsClient> ConnectClientAsync(CancellationToken token, bool autoInitialize = true)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                McpWebsocketsClient client = new McpWebsocketsClient { AutoInitialize = autoInitialize };
                if (await client.ConnectAsync(Url, token).ConfigureAwait(false))
                {
                    return client;
                }

                client.Dispose();
                await Task.Delay(50, token).ConfigureAwait(false);
            }

            throw new TimeoutException("WebSocket MCP client could not connect to test server.");
        }

        public async ValueTask DisposeAsync()
        {
            Server.Stop();
            _TokenSource.Cancel();
            await Task.WhenAny(_ServerTask, Task.Delay(1000)).ConfigureAwait(false);
            _TokenSource.Dispose();
            Server.Dispose();
        }
    }

    internal sealed class TestWebSocket : WebSocket
    {
        private WebSocketState _State = WebSocketState.Open;

        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => _State;

        public override string? SubProtocol => null;

        public bool Disposed { get; private set; }

        public override void Abort()
        {
            _State = WebSocketState.Aborted;
        }

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            _State = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            _State = WebSocketState.CloseSent;
            return Task.CompletedTask;
        }

        public override void Dispose()
        {
            Disposed = true;
            _State = WebSocketState.Closed;
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            return Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}
