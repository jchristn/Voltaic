namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;
    using Voltaic.Core;
    using Voltaic.Mcp;

    /// <summary>
    /// <c>UnknownToolHandler</c>: a host answers <c>tools/call</c> for a name that is not registered, on every server and
    /// every protocol revision, and without a handler the answer is unchanged.
    /// </summary>
    public static class McpUnknownToolSuites
    {
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(10);
        private static readonly string[] _Transports = { "stdio", "tcp", "websocket", "http" };
        private static readonly string[] _Revisions = { "2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25", "2026-07-28" };

        /// <summary>
        /// Cases.
        /// </summary>
        public static TestSuiteDescriptor Cases()
        {
            const string suiteId = "Mcp.UnknownTool";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (string transport in _Transports)
            {
                cases.Add(Case(suiteId, $"UnansweredIsUnchanged-{transport}", $"Without a handler, or when it returns null, an unknown tool gets the same -32602 error as before, on every revision over {transport}", ct => UnansweredAsync(transport, ct)));
                cases.Add(Case(suiteId, $"HandlerAnswers-{transport}", $"A handler's result reaches the client in the shape of its revision, on every revision over {transport}", ct => AnsweredAsync(transport, ct)));
            }

            cases.Add(Case(suiteId, "SettingPassesThroughOnEveryServer", "UnknownToolHandler is null by default and stored by every MCP server", ct =>
            {
                using McpServer stdio = new McpServer();
                using McpTcpServer tcp = new McpTcpServer(System.Net.IPAddress.Loopback, TestPorts.GetFreePort());
                using McpWebsocketsServer websocket = new McpWebsocketsServer("localhost", TestPorts.GetFreePort());
                using McpHttpServer http = new McpHttpServer("localhost", TestPorts.GetFreePort());
                TestAssert.True(stdio.UnknownToolHandler == null && tcp.UnknownToolHandler == null && websocket.UnknownToolHandler == null && http.UnknownToolHandler == null, "Null by default.");
                Func<McpUnknownToolCall, CancellationToken, Task<McpToolCallResult?>> handler = McpMatrixFixture.AnswerUnknownToolAsync;
                stdio.UnknownToolHandler = handler;
                tcp.UnknownToolHandler = handler;
                websocket.UnknownToolHandler = handler;
                http.UnknownToolHandler = handler;
                TestAssert.True(stdio.UnknownToolHandler == handler && tcp.UnknownToolHandler == handler && websocket.UnknownToolHandler == handler && http.UnknownToolHandler == handler, "Stored.");
                TestAssert.Throws<ArgumentNullException>(() => new McpUnknownToolCall(String.Empty), "A call needs a name.");
                return Task.CompletedTask;
            }));

            cases.Add(Case(suiteId, "CallerReachesHandler", "The authenticated caller, the arguments, and the revision reach the handler over HTTP and WebSocket", async ct =>
            {
                McpUnknownToolCall? seen = null;
                Func<McpUnknownToolCall, CancellationToken, Task<McpToolCallResult?>> handler = (call, token) =>
                {
                    seen = call;
                    return Task.FromResult<McpToolCallResult?>(McpToolCallResult.FromText(RpcCallContext.Current?.Principal ?? "nobody"));
                };
                AuthenticationResult alice = new AuthenticationResult { IsAuthenticated = true, Principal = "alice", Claims = new Dictionary<string, string> { { "role", "admin" } } };

                await using HttpMcpTestServerFixture http = await HttpMcpTestServerFixture.StartAsync(ct, s =>
                {
                    s.AuthenticationHandler = _ => Task.FromResult(alice);
                    s.UnknownToolHandler = handler;
                }).ConfigureAwait(false);
                using (McpHttpClient client = new McpHttpClient())
                {
                    TestAssert.True(await client.ConnectStreamableAsync(http.BaseUrl, token: ct).ConfigureAwait(false), "HTTP connects.");
                    McpToolCallResult result = await CallAsync((m, p) => client.CallAsync<McpToolCallResult>(m, p, 10000, ct), "gone", new Dictionary<string, object?> { { "x", 1 } }).ConfigureAwait(false);
                    AssertSeen(seen, result, "HTTP");
                }

                seen = null;
                await using WebSocketMcpFixture ws = await WebSocketMcpFixture.StartAsync(ct, s =>
                {
                    s.AuthenticationHandler = _ => Task.FromResult(alice);
                    s.UnknownToolHandler = handler;
                }).ConfigureAwait(false);
                using (McpWebsocketsClient client = await ws.ConnectClientAsync(ct).ConfigureAwait(false))
                {
                    McpToolCallResult result = await CallAsync((m, p) => client.CallAsync<McpToolCallResult>(m, p, 10000, ct), "gone", new Dictionary<string, object?> { { "x", 1 } }).ConfigureAwait(false);
                    AssertSeen(seen, result, "WebSocket");
                }
            }));

            cases.Add(Case(suiteId, "RateLimitAppliesOnlyWithHandler", "Calls answered by a handler count against the tool-call limit; without a handler unknown names stay unlimited errors", async ct =>
            {
                int calls = 0;
                McpTcpServer? server = null;
                await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartMcpTcpAsync(ct, s =>
                {
                    server = s;
                    s.RateLimits.ToolCallsPerSecond = 1;
                    s.UnknownToolHandler = (call, token) =>
                    {
                        Interlocked.Increment(ref calls);
                        return Task.FromResult<McpToolCallResult?>(McpToolCallResult.FromText("answered"));
                    };
                }).ConfigureAwait(false);
                using McpTcpClient client = await ConnectAsync(fixture.Port, ct).ConfigureAwait(false);

                List<McpToolCallResult> results = new List<McpToolCallResult>();
                for (int i = 0; i < 5; i++) results.Add(await CallAsync((m, p) => client.CallAsync<McpToolCallResult>(m, p, 10000, ct), "gone").ConfigureAwait(false));
                McpToolCallResult refused = results.First(result => result.IsError == true);
                TestAssert.True(Text(refused).Contains("rate limit of 1 tool calls per second", StringComparison.Ordinal), "The refusal is the one registered tools give: " + Text(refused));
                TestAssert.True(calls < 5, "A refused call does not reach the handler.");

                server!.UnknownToolHandler = null;
                for (int i = 0; i < 3; i++)
                {
                    Exception error = await CaptureAsync(() => CallAsync((m, p) => client.CallAsync<McpToolCallResult>(m, p, 10000, ct), "gone")).ConfigureAwait(false);
                    TestAssert.True(error.Message.Contains("'gone' was not found", StringComparison.Ordinal), "Without a handler the error is never replaced by a rate limit: " + error.Message);
                }
            }));

            cases.Add(Case(suiteId, "ExceptionsMatchRegisteredTools", "McpProtocolException, McpToolException, and other exceptions have the same effect as from a registered tool, with and without IncludeToolExceptionMessages", async ct =>
            {
                McpTcpServer? server = null;
                List<string> logs = new List<string>();
                Exception toThrow = new InvalidOperationException("secret-host is down");
                await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartMcpTcpAsync(ct, s =>
                {
                    server = s;
                    s.Log += (sender, message) => { lock (logs) logs.Add(message); };
                    s.RegisterTool("known", "Throws.", new Dictionary<string, object> { { "type", "object" } }, args => throw toThrow);
                    s.UnknownToolHandler = (call, token) => throw toThrow;
                }).ConfigureAwait(false);
                await using McpRawStreamChannel channel = await McpRawStreamChannel.ConnectTcpAsync(fixture.Port, ct).ConfigureAwait(false);
                await InitializeAsync(channel, "2025-11-25", ct).ConfigureAwait(false);

                Exception[] exceptions =
                {
                    toThrow,
                    new McpToolException("Pick another tool."),
                    new McpProtocolException(-32050, "Custom", new Dictionary<string, object> { { "why", "because" } }),
                    new OperationCanceledException("not the request's token")
                };
                int id = 0;
                foreach (bool include in new[] { false, true })
                {
                    server!.IncludeToolExceptionMessages = include;
                    foreach (Exception exception in exceptions)
                    {
                        toThrow = exception;
                        string known = await AskAsync(channel, "k" + id, "known", "{}", ct).ConfigureAwait(false);
                        string unknown = await AskAsync(channel, "u" + id, "ghost", "{}", ct).ConfigureAwait(false);
                        string expected = known.Replace("known", "ghost", StringComparison.Ordinal).Replace($"\"k{id}\"", $"\"u{id}\"", StringComparison.Ordinal);
                        TestAssert.Equal(expected, unknown, $"{exception.GetType().Name} with messages {include}: expected {expected} but got {unknown}");
                        if (!include) TestAssert.False(unknown.Contains("secret-host", StringComparison.Ordinal), "Details are hidden by default.");
                        id++;
                    }
                }

                lock (logs) TestAssert.True(logs.Any(line => line.Contains("secret-host", StringComparison.Ordinal)), "The details go to the log.");
            }));

            cases.Add(Case(suiteId, "CancellationReachesHandler", "notifications/cancelled cancels the handler's token and the call gets no response", async ct =>
            {
                TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource<bool> cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartMcpTcpAsync(ct, s =>
                {
                    s.UnknownToolHandler = async (call, token) =>
                    {
                        token.Register(() => cancelled.TrySetResult(true));
                        started.TrySetResult(true);
                        await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                        return null;
                    };
                }).ConfigureAwait(false);
                await using McpRawStreamChannel channel = await McpRawStreamChannel.ConnectTcpAsync(fixture.Port, ct).ConfigureAwait(false);
                await InitializeAsync(channel, "2025-11-25", ct).ConfigureAwait(false);
                await channel.SendAsync(Call("slow", "hang", "{}", null), ct).ConfigureAwait(false);
                await started.Task.WaitAsync(_Wait, ct).ConfigureAwait(false);
                await channel.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":\"slow\"}}", ct).ConfigureAwait(false);
                await cancelled.Task.WaitAsync(_Wait, ct).ConfigureAwait(false);
                await channel.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":\"after\",\"method\":\"ping\"}", ct).ConfigureAwait(false);
                string next = Receive(channel, null);
                TestAssert.True(next.Contains("\"after\"", StringComparison.Ordinal), "The cancelled call gets no response; the next answer is the ping's: " + next);
            }));

            cases.Add(Case(suiteId, "RegisteredToolsWin", "A tool registered later is called instead of the handler, the handler takes over again when it is removed, and tools/list never shows the handler", async ct =>
            {
                McpTcpServer? server = null;
                List<string> names = new List<string>();
                await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartMcpTcpAsync(ct, s =>
                {
                    server = s;
                    s.UnknownToolHandler = (call, token) =>
                    {
                        names.Add(call.Name);
                        return Task.FromResult<McpToolCallResult?>(McpToolCallResult.FromText("from handler"));
                    };
                }).ConfigureAwait(false);
                using McpTcpClient client = await ConnectAsync(fixture.Port, ct).ConfigureAwait(false);
                Func<string, Task<McpToolCallResult>> call = name => CallAsync((m, p) => client.CallAsync<McpToolCallResult>(m, p, 10000, ct), name);

                TestAssert.Equal("from handler", Text(await call("late").ConfigureAwait(false)));
                McpListToolsResult before = await client.CallAsync<McpListToolsResult>("tools/list", null, 10000, ct).ConfigureAwait(false);
                TestAssert.Equal(0, before.Tools.Count, "A handler adds nothing to tools/list.");
                server!.RegisterTool("late", "Registered later.", new Dictionary<string, object> { { "type", "object" } }, args => (object)"from tool");
                TestAssert.Equal("from tool", Text(await call("late").ConfigureAwait(false)));
                server.UnregisterTool("late");
                TestAssert.Equal("from handler", Text(await call("late").ConfigureAwait(false)));
                TestAssert.Equal(2, names.Count, "The handler sees only calls of unregistered names.");

                await using McpRawStreamChannel channel = await McpRawStreamChannel.ConnectTcpAsync(fixture.Port, ct).ConfigureAwait(false);
                await InitializeAsync(channel, "2025-11-25", ct).ConfigureAwait(false);
                foreach (string name in new[] { "\"\"", "\"  \"", "null", "5" })
                {
                    await channel.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":\"bad\",\"method\":\"tools/call\",\"params\":{\"name\":" + name + "}}", ct).ConfigureAwait(false);
                    TestAssert.True(Receive(channel, "bad").Contains("-32602", StringComparison.Ordinal), $"A call named {name} is invalid.");
                }

                await channel.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":\"list\",\"method\":\"tools/call\",\"params\":{\"name\":\"late\",\"arguments\":[1]}}", ct).ConfigureAwait(false);
                TestAssert.True(Receive(channel, "list").Contains("-32602", StringComparison.Ordinal), "Arguments must be an object.");
                TestAssert.Equal(2, names.Count, "Calls tools/call does not accept never reach the handler.");
            }));

            cases.Add(Case(suiteId, "ProgressAndLogsWork", "McpToolCallContext is available to the handler, so it can report progress", async ct =>
            {
                await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartMcpTcpAsync(ct, s =>
                {
                    s.UnknownToolHandler = async (call, token) =>
                    {
                        McpToolCallContext context = McpToolCallContext.Current!;
                        await context.ReportProgressAsync(1, 1, "looking", token).ConfigureAwait(false);
                        return McpToolCallResult.FromText(context.ToolName + " " + context.CanRequestInput);
                    };
                }).ConfigureAwait(false);
                await using McpRawStreamChannel channel = await McpRawStreamChannel.ConnectTcpAsync(fixture.Port, ct).ConfigureAwait(false);
                await InitializeAsync(channel, "2025-11-25", ct).ConfigureAwait(false);
                await channel.SendAsync(Call("p", "gone", "{}", "\"_meta\":{\"progressToken\":\"t\"}"), ct).ConfigureAwait(false);
                string? progress = channel.Receive(_Wait);
                TestAssert.True(progress != null && progress.Contains("notifications/progress", StringComparison.Ordinal), "Progress precedes the response: " + progress);
                TestAssert.True(Receive(channel, "p").Contains("gone False", StringComparison.Ordinal), "The context names the tool.");
            }));

            cases.Add(Case(suiteId, "TelemetryLabelsAreBounded", "Unknown-tool calls have the outcome unknown_tool and the tool label _OTHER, answered or not", async ct =>
            {
                using TelemetryCapture capture = new TelemetryCapture();
                await using TcpJsonRpcFixture fixture = await TcpJsonRpcFixture.StartMcpTcpAsync(ct, s =>
                {
                    s.UnknownToolHandler = (call, token) => Task.FromResult<McpToolCallResult?>(call.Name == "client-invented-name" ? McpToolCallResult.FromText("answered") : null);
                }).ConfigureAwait(false);
                using McpTcpClient client = await ConnectAsync(fixture.Port, ct).ConfigureAwait(false);
                await CallAsync((m, p) => client.CallAsync<McpToolCallResult>(m, p, 10000, ct), "client-invented-name").ConfigureAwait(false);
                await CaptureAsync(() => CallAsync((m, p) => client.CallAsync<McpToolCallResult>(m, p, 10000, ct), "client-invented-other")).ConfigureAwait(false);
                await Task.Delay(100, ct).ConfigureAwait(false);

                List<CapturedMeasurement> calls = capture.Find(VoltaicTelemetryNames.McpToolDuration, VoltaicTelemetryNames.AttrToolName, "_OTHER", VoltaicTelemetryNames.AttrOutcome, "unknown_tool").ToList();
                TestAssert.True(calls.Count >= 2, $"Both calls are unknown_tool under _OTHER: {calls.Count}.");
                TestAssert.Equal(0, capture.Find(VoltaicTelemetryNames.McpToolDuration, VoltaicTelemetryNames.AttrToolName, "client-invented-name").Count, "The client's name is never a label.");
            }));

            return new TestSuiteDescriptor(suiteId, "Answering calls of unregistered tools", cases);
        }

        private static async Task UnansweredAsync(string transport, CancellationToken ct)
        {
            foreach (bool withHandler in new[] { false, true })
            {
                foreach (string revision in _Revisions)
                {
                    await using McpMatrixConnection connection = await McpMatrixConnection.OpenAsync(transport, ct, withHandler).ConfigureAwait(false);
                    string? meta = await PrepareAsync(connection.Channel, revision, ct).ConfigureAwait(false);
                    await connection.Channel.SendAsync(Call("u", "missing", "{}", meta), ct).ConfigureAwait(false);
                    string answer = Receive(connection.Channel, "u");
                    TestAssert.Equal(
                        "{\"jsonrpc\":\"2.0\",\"error\":{\"code\":-32602,\"message\":\"Tool \\u0027missing\\u0027 was not found.\"},\"id\":\"u\"}",
                        answer,
                        $"{revision} over {transport}, handler {withHandler}: {answer}");
                }
            }
        }

        private static async Task AnsweredAsync(string transport, CancellationToken ct)
        {
            foreach (string revision in _Revisions)
            {
                string where = $"{revision} over {transport}";
                await using McpMatrixConnection connection = await McpMatrixConnection.OpenAsync(transport, ct, true).ConfigureAwait(false);
                string? meta = await PrepareAsync(connection.Channel, revision, ct).ConfigureAwait(false);
                await connection.Channel.SendAsync(Call("a", "portray", "{\"n\":7}", meta), ct).ConfigureAwait(false);
                JsonProbe result = TestJson.ParseRoot(Receive(connection.Channel, "a")).Get("result");
                TestAssert.Equal($"'portray' is now 'describe' (n=7, revision {revision}).", result.Get("content")[0].Get("text").String(), $"The handler's text arrives ({where}).");
                TestAssert.True(result.Get("isError").Bool(), $"isError is kept ({where}).");
                TestAssert.Equal(String.CompareOrdinal(revision, "2025-06-18") >= 0, result.Has("structuredContent"), $"structuredContent exists only from 2025-06-18 ({where}).");
                TestAssert.Equal(revision == "2026-07-28", result.Has("resultType"), $"resultType exists only on 2026-07-28 ({where}).");
                if (revision == "2026-07-28") TestAssert.Equal("complete", result.Get("resultType").String(), where);
            }
        }

        // Initializes a handshake session, or switches the channel to stateless requests; returns the _meta member that
        // every request of the revision needs, or null.
        private static async Task<string?> PrepareAsync(IMcpRawChannel channel, string revision, CancellationToken ct)
        {
            if (revision != McpProtocol.ProtocolVersion20260728)
            {
                await InitializeAsync(channel, revision, ct).ConfigureAwait(false);
                return null;
            }

            channel.Stateless = true;
            channel.ProtocolVersion = revision;
            return McpStrictSuites.Meta("{}");
        }

        private static async Task InitializeAsync(IMcpRawChannel channel, string revision, CancellationToken ct)
        {
            await channel.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":\"init\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + revision + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"t\",\"version\":\"1\"}}}", ct).ConfigureAwait(false);
            Receive(channel, "init");
            if (String.CompareOrdinal(revision, "2025-06-18") >= 0) channel.ProtocolVersion = revision;
            await channel.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", ct).ConfigureAwait(false);
        }

        private static string Call(string id, string name, string arguments, string? meta)
        {
            return "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"method\":\"tools/call\",\"params\":{\"name\":\"" + name + "\",\"arguments\":" + arguments + (meta == null ? String.Empty : "," + meta) + "}}";
        }

        private static async Task<string> AskAsync(IMcpRawChannel channel, string id, string name, string arguments, CancellationToken ct)
        {
            await channel.SendAsync(Call(id, name, arguments, null), ct).ConfigureAwait(false);
            return Receive(channel, id);
        }

        // The raw text of the next response (with the ID, when one is given), answering pings and skipping notifications.
        private static string Receive(IMcpRawChannel channel, string? id)
        {
            DateTime deadline = DateTime.UtcNow + _Wait;
            while (DateTime.UtcNow < deadline)
            {
                string? line = channel.Receive(deadline - DateTime.UtcNow);
                if (line == null) break;
                if (McpRevisionMatrixSuites.AnswerServerRequest(channel, line)) continue;
                JsonProbe message = TestJson.ParseRoot(line);
                if (message.Has("method")) continue;
                if (id == null || (message.Has("id") && message.Get("id").String() == id)) return line.Trim();
            }

            throw new TimeoutException($"No response with id {id} arrived over {channel.Transport}.");
        }

        private static async Task<McpTcpClient> ConnectAsync(int port, CancellationToken ct)
        {
            McpTcpClient client = new McpTcpClient();
            TestAssert.True(await client.ConnectAsync("127.0.0.1", port, ct).ConfigureAwait(false), "The client connects.");
            return client;
        }

        private static Task<McpToolCallResult> CallAsync(Func<string, object, Task<McpToolCallResult>> call, string name, Dictionary<string, object?>? arguments = null)
        {
            return call("tools/call", new Dictionary<string, object?> { { "name", name }, { "arguments", arguments ?? new Dictionary<string, object?>() } });
        }

        private static async Task<Exception> CaptureAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return ex;
            }

            throw new InvalidOperationException("The call should have failed.");
        }

        private static void AssertSeen(McpUnknownToolCall? seen, McpToolCallResult result, string transport)
        {
            TestAssert.Equal("gone", seen?.Name, $"The name reaches the handler ({transport}).");
            TestAssert.Equal(1L, seen!.Arguments?.GetInt64("x") ?? 0, $"The arguments reach the handler ({transport}).");
            TestAssert.Equal("2025-11-25", seen.ProtocolVersion, $"The revision reaches the handler ({transport}).");
            TestAssert.Equal("alice", seen.Caller?.Principal, $"The caller reaches the handler ({transport}).");
            TestAssert.Equal("admin", seen.Caller!.Claims["role"], $"The caller's claims reach the handler ({transport}).");
            TestAssert.Equal("alice", Text(result), $"RpcCallContext.Current is the same caller ({transport}).");
        }

        private static string Text(McpToolCallResult result)
        {
            return String.Join(" ", result.Content.OfType<JsonElement>().Select(block => block.GetProperty("text").GetString()));
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "mcp", "tools", "unknown-tool" });
        }
    }
}
