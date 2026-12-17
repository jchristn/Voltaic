namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;
    using Voltaic.A2A;

    /// <summary>
    /// The A2A protocol version a request asks for: accepted when Voltaic speaks it and refused with
    /// <see cref="A2AErrorCode.VersionNotSupported"/> otherwise, for every operation on every binding.
    /// </summary>
    public static class A2AVersionSuites
    {
        private static readonly string?[] _Accepted = { "1.0", "1.0.3", null, "" };
        private static readonly string[] _Refused = { "0.3", "9.9", "1.1", "2.0.0", "garbage", "1", "1.0.0.0", "1.0, 9.9", "-1.0" };

        /// <summary>
        /// Cases.
        /// </summary>
        public static TestSuiteDescriptor Cases()
        {
            const string suiteId = "A2A.Version";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (string binding in A2ABindingFixture.Bindings)
            {
                cases.Add(Case(suiteId, $"VersionsAreChecked-{binding}", $"1.0, 1.0.3, and a missing or empty version are served; every other value is VersionNotSupported, over {binding}", ct => MatrixAsync(binding, ct)));
                cases.Add(Case(suiteId, $"EveryOperationIsChecked-{binding}", $"Every operation refuses an unsupported version before it does anything, over {binding}", ct => EveryOperationAsync(binding, ct)));
            }

            foreach (string binding in A2ABindingFixture.Bindings)
            {
                cases.Add(Case(suiteId, $"RequireVersionHeader-{binding}", $"With RequireVersionHeader a missing or empty version is refused and 1.0 is served, over {binding}", ct => RequiredAsync(binding, ct)));
            }

            cases.Add(Case(suiteId, "QueryParameterIsRead", "A2A-Version is read from the query on the HTTP bindings, and a header wins over it", QueryAsync));
            cases.Add(Case(suiteId, "WireErrors", "An unsupported version is -32009 with HTTP 200 in JSON-RPC and HTTP 400 with the reason VERSION_NOT_SUPPORTED in HTTP+JSON", WireErrorsAsync));
            cases.Add(Case(suiteId, "PlainErrorToStreamIsRaised", "When a server answers a JSON-RPC streaming request with a plain JSON error instead of a stream, the client raises it", PlainErrorAsync));
            cases.Add(Case(suiteId, "PublicCardNeedsNoVersion", "The public Agent Card is served whatever version is asked for, so a client can find out what is supported", PublicCardAsync));
            return new TestSuiteDescriptor(suiteId, "A2A protocol version checks", cases);
        }

        private static ScriptedAgent Agent()
        {
            return new ScriptedAgent(async (context, queue, updater, token) => await updater.CompleteAsync(token: token).ConfigureAwait(false));
        }

        private static async Task MatrixAsync(string binding, CancellationToken ct)
        {
            HeaderOverrideHandler transport = new HeaderOverrideHandler(A2AProtocol.VersionHeader, null);
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, Agent(), ct, transport: transport).ConfigureAwait(false);
            foreach (string? version in _Accepted)
            {
                transport.Value = version;
                SendMessageResponse sent = await fixture.SendAsync(A2ABindingFixture.Request("go"), ct).ConfigureAwait(false);
                TestAssert.Equal(TaskState.Completed, sent.Task!.Status.State, $"Version '{version ?? "(none)"}' is served.");
            }

            foreach (string version in _Refused)
            {
                transport.Value = version;
                A2AProtocolException error = await FailureAsync(() => fixture.ListAsync(ct)).ConfigureAwait(false);
                TestAssert.Equal(A2AErrorCode.VersionNotSupported, error.ErrorCode, $"Version '{version}' is refused, got {error.ErrorCode}: {error.Message}");
                TestAssert.True(error.Message.Contains("1.0", StringComparison.Ordinal), "The message names the supported version: " + error.Message);
                TestAssert.Equal("1.0", String.Join(",", error.SupportedVersions), $"The client reads the supported versions ({binding}).");
            }
        }

        private static async Task RequiredAsync(string binding, CancellationToken ct)
        {
            HeaderOverrideHandler transport = new HeaderOverrideHandler(A2AProtocol.VersionHeader, null);
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, Agent(), ct, http: s => s.RequireVersionHeader = true, grpc: s => s.RequireVersionHeader = true, transport: transport).ConfigureAwait(false);
            foreach (string? version in new string?[] { null, "" })
            {
                transport.Value = version;
                A2AProtocolException error = await FailureAsync(() => fixture.ListAsync(ct)).ConfigureAwait(false);
                TestAssert.Equal(A2AErrorCode.VersionNotSupported, error.ErrorCode);
                TestAssert.True(error.Message.Contains("required", StringComparison.Ordinal), error.Message);
            }

            transport.Value = "1.0";
            await fixture.ListAsync(ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.OK, await StatusAsync(fixture, A2AProtocol.AgentCardPath, null, ct).ConfigureAwait(false), "The public card needs no version.");
            TestAssert.Equal("1.0", String.Join(",", A2AProtocol.SupportedVersions));
            TestAssert.Equal(0, new A2AProtocolException(A2AErrorCode.TaskNotFound, "x").SupportedVersions.Count, "Other errors have none.");
        }

        private static async Task EveryOperationAsync(string binding, CancellationToken ct)
        {
            HeaderOverrideHandler transport = new HeaderOverrideHandler(A2AProtocol.VersionHeader, "9.9");
            int runs = 0;
            ScriptedAgent agent = new ScriptedAgent((context, queue, updater, token) =>
            {
                Interlocked.Increment(ref runs);
                return updater.CompleteAsync(token: token).AsTask();
            });
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, agent, ct, transport: transport).ConfigureAwait(false);
            List<KeyValuePair<string, Func<Task>>> operations = new List<KeyValuePair<string, Func<Task>>>
            {
                new KeyValuePair<string, Func<Task>>("SendMessage", () => fixture.SendAsync(A2ABindingFixture.Request("go"), ct)),
                new KeyValuePair<string, Func<Task>>("GetTask", () => fixture.GetAsync("t", ct)),
                new KeyValuePair<string, Func<Task>>("ListTasks", () => fixture.ListAsync(ct)),
                new KeyValuePair<string, Func<Task>>("CancelTask", () => fixture.CancelAsync("t", ct)),
                new KeyValuePair<string, Func<Task>>("ListTaskPushNotificationConfigs", () => fixture.ListPushConfigsAsync("t", ct)),
                new KeyValuePair<string, Func<Task>>("GetExtendedAgentCard", () => fixture.GetExtendedCardAsync(ct)),
                new KeyValuePair<string, Func<Task>>("SendStreamingMessage", () => DrainAsync(fixture.StreamAsync(A2ABindingFixture.Request("go"), ct))),
                new KeyValuePair<string, Func<Task>>("SubscribeToTask", () => DrainAsync(fixture.SubscribeAsync("t", ct)))
            };
            foreach (KeyValuePair<string, Func<Task>> operation in operations)
            {
                A2AProtocolException error = await FailureAsync(operation.Value).ConfigureAwait(false);
                TestAssert.Equal(A2AErrorCode.VersionNotSupported, error.ErrorCode, $"{operation.Key} over {binding}: {error.ErrorCode} {error.Message}");
            }

            TestAssert.Equal(0, runs, "The agent never runs.");
        }

        private static async Task QueryAsync(CancellationToken ct)
        {
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync("http+json", Agent(), ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.BadRequest, await StatusAsync(fixture, "/tasks?A2A-Version=9.9", null, ct).ConfigureAwait(false), "The query is read.");
            TestAssert.Equal(HttpStatusCode.OK, await StatusAsync(fixture, "/tasks?A2A-Version=1.0", null, ct).ConfigureAwait(false));
            TestAssert.Equal(HttpStatusCode.OK, await StatusAsync(fixture, "/tasks?A2A-Version=9.9", "1.0", ct).ConfigureAwait(false), "The header wins.");
            TestAssert.Equal(HttpStatusCode.BadRequest, await StatusAsync(fixture, "/tasks?A2A-Version=1.0", "9.9", ct).ConfigureAwait(false), "The header wins.");

            string rpc = await PostRpcAsync(fixture, "/a2a?A2A-Version=9.9", null, ct).ConfigureAwait(false);
            TestAssert.Equal(-32009, TestJson.ParseRoot(rpc).Get("error").Get("code").Int(), rpc);
        }

        private static async Task WireErrorsAsync(CancellationToken ct)
        {
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync("http+json", Agent(), ct).ConfigureAwait(false);
            JsonProbe rpc = TestJson.ParseRoot(await PostRpcAsync(fixture, "/a2a", "9.9", ct).ConfigureAwait(false));
            TestAssert.Equal(7, rpc.Get("id").Int(), "The error answers the request's id.");
            TestAssert.Equal(-32009, rpc.Get("error").Get("code").Int());
            TestAssert.Equal("1.0", rpc.Get("error").Get("data").Get("supportedVersions")[0].String());

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, fixture.BaseUrl + "/tasks");
            request.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, "9.9");
            using HttpResponseMessage response = await fixture.Http.SendAsync(request, ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            JsonProbe error = TestJson.ParseRoot(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Get("error");
            TestAssert.Equal(400, error.Get("code").Int());
            TestAssert.Equal("FAILED_PRECONDITION", error.Get("status").String());
            TestAssert.Equal("VERSION_NOT_SUPPORTED", error.Get("details")[0].Get("reason").String());
            TestAssert.Equal("1.0", error.Get("details")[0].Get("metadata").Get("supportedVersions").String());

            // A very long or odd value is not echoed whole.
            using HttpRequestMessage longRequest = new HttpRequestMessage(HttpMethod.Get, fixture.BaseUrl + "/tasks");
            longRequest.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, new string('9', 4000));
            using HttpResponseMessage longResponse = await fixture.Http.SendAsync(longRequest, ct).ConfigureAwait(false);
            string longBody = await longResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.BadRequest, longResponse.StatusCode);
            TestAssert.True(longBody.Length < 1000, "The value is shortened in the error.");
        }

        private static async Task PlainErrorAsync(CancellationToken ct)
        {
            using HttpListener agent = new HttpListener();
            int port = TestPorts.GetFreePort();
            agent.Prefixes.Add($"http://127.0.0.1:{port}/");
            agent.Start();
            string[] bodies =
            {
                "{\"jsonrpc\":\"2.0\",\"id\":\"1\",\"error\":{\"code\":-32009,\"message\":\"no\",\"data\":{\"supportedVersions\":[\"0.3\",\"2.0\"]}}}",
                "{\"jsonrpc\":\"2.0\",\"id\":\"1\",\"result\":{}}"
            };
            Task server = Task.Run(async () =>
            {
                foreach (string body in bodies)
                {
                    HttpListenerContext context = await agent.GetContextAsync().ConfigureAwait(false);
                    byte[] bytes = Encoding.UTF8.GetBytes(body);
                    context.Response.ContentType = "application/json; charset=utf-8";
                    context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                    context.Response.Close();
                }
            }, ct);
            using A2AClient client = new A2AClient($"http://127.0.0.1:{port}/a2a");
            A2AProtocolException refused = await FailureAsync(() => DrainAsync(client.SubscribeToTaskAsync(new SubscribeToTaskRequest { Id = "t" }, ct))).ConfigureAwait(false);
            TestAssert.Equal(A2AErrorCode.VersionNotSupported, refused.ErrorCode);
            TestAssert.Equal("0.3,2.0", String.Join(",", refused.SupportedVersions));
            A2AProtocolException odd = await FailureAsync(() => DrainAsync(client.SubscribeToTaskAsync(new SubscribeToTaskRequest { Id = "t" }, ct))).ConfigureAwait(false);
            TestAssert.Equal(A2AErrorCode.InvalidAgentResponse, odd.ErrorCode);
            await server.ConfigureAwait(false);
        }

        private static async Task PublicCardAsync(CancellationToken ct)
        {
            foreach (string binding in A2ABindingFixture.Bindings)
            {
                await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, Agent(), ct).ConfigureAwait(false);
                TestAssert.Equal(HttpStatusCode.OK, await StatusAsync(fixture, A2AProtocol.AgentCardPath, "9.9", ct).ConfigureAwait(false), binding);
            }
        }

        internal static async Task<HttpStatusCode> StatusAsync(A2ABindingFixture fixture, string path, string? version, CancellationToken ct)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, fixture.BaseUrl + path);
            if (version != null) request.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, version);
            using HttpResponseMessage response = await fixture.Http.SendAsync(request, ct).ConfigureAwait(false);
            return response.StatusCode;
        }

        private static async Task<string> PostRpcAsync(A2ABindingFixture fixture, string path, string? version, CancellationToken ct)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, fixture.BaseUrl + path)
            {
                Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ListTasks\",\"params\":{}}", Encoding.UTF8, "application/json")
            };
            if (version != null) request.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, version);
            using HttpResponseMessage response = await fixture.Http.SendAsync(request, ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.OK, response.StatusCode, "JSON-RPC errors use HTTP 200.");
            return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }

        private static async Task DrainAsync(IAsyncEnumerable<StreamResponse> stream)
        {
            await foreach (StreamResponse item in stream.ConfigureAwait(false))
            {
            }
        }

        internal static async Task<A2AProtocolException> FailureAsync(Func<Task> action)
        {
            try
            {
                await action().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (A2AProtocolException ex)
            {
                return ex;
            }

            throw new InvalidOperationException("The call should have failed.");
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "a2a", "a2a-version" });
        }
    }
}
