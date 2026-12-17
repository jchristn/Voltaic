namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;
    using Voltaic.A2A;
    using Voltaic.Core;

    /// <summary>
    /// <see cref="A2AEndpoint"/> on every host: the same scenario over <see cref="A2AHttpServer"/>,
    /// <see cref="A2AGrpcServer"/>, no server at all, and ASP.NET Core, then several agents, tenants, and the host's own calls.
    /// </summary>
    public static class A2AHostSuites
    {
        /// <summary>
        /// Cases.
        /// </summary>
        public static TestSuiteDescriptor Cases()
        {
            const string suiteId = "A2A.Hosts";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (string target in A2AHostFixture.Targets)
            {
                cases.Add(Case(suiteId, $"EveryOperation-{target}", $"Every operation works on {target}, and errors keep their codes", ct => EveryOperationAsync(target, ct)));
                cases.Add(Case(suiteId, $"CallContext-{target}", $"The agent and the store see the caller, tenant, binding, and headers on {target}", ct => ContextAsync(target, ct)));
                cases.Add(Case(suiteId, $"Disconnect-{target}", $"On {target} a client that leaves a stream does not stop the task, and its subscription is released", ct => DisconnectAsync(target, ct)));
                cases.Add(Case(suiteId, $"ResolvedByTenant-{target}", $"A resolver picks the agent by tenant on {target}, and an unknown tenant finds none", ct => ResolvedByTenantAsync(target, ct)));
            }

            foreach (string target in A2AHostFixture.Targets.Where(target => target != "grpc"))
            {
                cases.Add(Case(suiteId, $"AgentsPath-{target}", $"With AgentsPath each agent has its own URLs on {target}, and tasks with equal IDs stay apart", ct => AgentsPathAsync(target, ct)));
                cases.Add(Case(suiteId, $"Card-{target}", $"The card has an ETag and answers a conditional request with 304 on {target}", ct => CardAsync(target, ct)));
            }

            cases.Add(Case(suiteId, "TenantPaths", "Every HTTP+JSON route works below a tenant, the body may repeat it, and two different tenants are refused", TenantPathsAsync));
            cases.Add(Case(suiteId, "SharedEndpoint", "One endpoint on an HTTP and a gRPC server serves the same tasks, and outlives both servers", SharedEndpointAsync));
            cases.Add(Case(suiteId, "InProcess", "Calls without a context act for the host; from inside an agent they act for its caller", InProcessAsync));
            cases.Add(Case(suiteId, "RequestRules", "A failed caller, null, an unknown path, and a disposed endpoint are refused, and GET cancels nothing", RequestRulesAsync));
            cases.Add(Case(suiteId, "Registry", "Agents are added and removed while the endpoint runs", RegistryAsync));
            cases.Add(Case(suiteId, "ExtendedCardPerCaller", "ExtendedCardSelector gives each caller its own extended card", ExtendedCardAsync));
            cases.Add(Case(suiteId, "DisposeCancels", "Disposing the endpoint cancels running handlers", DisposeCancelsAsync));
            cases.Add(Case(suiteId, "ServerWithResolver", "A server over several agents refuses the single-agent properties", ServerWithResolverAsync));
            return new TestSuiteDescriptor(suiteId, "A2A endpoint on every host", cases);
        }

        internal static ScriptedAgent Worker()
        {
            return new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                string text = context.Message.Parts[0].Text ?? String.Empty;
                if (text == "fail") throw new InvalidOperationException("secret detail");
                if (text == "wait") await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                if (text.StartsWith("ask", StringComparison.Ordinal)) await updater.UpdateStatusAsync(TaskState.InputRequired, token: token).ConfigureAwait(false);
                else await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
        }

        private static async Task EveryOperationAsync(string target, CancellationToken ct)
        {
            AgentCard extended = A2ABindingFixture.CreateCard("https://agent.example.com");
            extended.Name = "Extended";
            A2AEndpoint endpoint = new A2AEndpoint(new A2AAgent(String.Empty, A2ABindingFixture.CreateCard("https://agent.example.com"), Worker()) { ExtendedCard = extended });
            await using A2AHostFixture fixture = await A2AHostFixture.StartAsync(target, endpoint, ct).ConfigureAwait(false);
            A2ATestCaller caller = fixture.CallerAs("ann");

            SendMessageResponse sent = await caller.SendAsync(A2ABindingFixture.Request("ask"), ct).ConfigureAwait(false);
            string id = sent.Task!.Id;
            TestAssert.Equal(TaskState.InputRequired, sent.Task.Status.State);
            TestAssert.Equal(id, (await caller.GetAsync(id, ct).ConfigureAwait(false)).Id);
            TestAssert.Equal(1, (await caller.ListAsync(ct).ConfigureAwait(false)).TotalSize);

            TestAssert.Equal("c1", (await caller.CreatePushAsync(id, "https://hooks.example.com/a", ct).ConfigureAwait(false)).Id);
            TestAssert.Equal(1, (await caller.ListPushAsync(id, ct).ConfigureAwait(false)).Configs.Count);
            TestAssert.Equal("https://hooks.example.com/a", (await caller.GetPushAsync(id, ct).ConfigureAwait(false)).PushNotificationConfig.Url);
            await caller.DeletePushAsync(id, ct).ConfigureAwait(false);
            TestAssert.Equal(0, (await caller.ListPushAsync(id, ct).ConfigureAwait(false)).Configs.Count);

            IAsyncEnumerator<StreamResponse> subscription = caller.Subscribe(id, ct).GetAsyncEnumerator(ct);
            await using (subscription.ConfigureAwait(false))
            {
                TestAssert.True(await subscription.MoveNextAsync().ConfigureAwait(false), "The subscription starts.");
                TestAssert.Equal(id, subscription.Current.Task!.Id, "It starts with the task.");
                TestAssert.Equal(TaskState.Canceled, (await caller.CancelAsync(id, ct).ConfigureAwait(false)).Status.State);
                TestAssert.True(await subscription.MoveNextAsync().ConfigureAwait(false), "The subscription goes on.");
                TestAssert.Equal(TaskState.Canceled, subscription.Current.StatusUpdate!.Status.State);
                TestAssert.False(await subscription.MoveNextAsync().ConfigureAwait(false), "It ends after the terminal event.");
            }

            List<StreamResponse> events = await caller.StreamAsync(A2ABindingFixture.Request("go"), ct).ConfigureAwait(false);
            TestAssert.Equal("Working,Completed", String.Join(",", events.Select(item => item.StatusUpdate!.Status.State)));
            TestAssert.Equal("Extended", (await caller.GetExtendedCardAsync(ct).ConfigureAwait(false)).Name);

            TestAssert.Equal(A2AErrorCode.TaskNotFound, (await ErrorAsync(() => caller.GetAsync("nope", ct)).ConfigureAwait(false)).ErrorCode);
            TestAssert.Equal(A2AErrorCode.TaskNotFound, (await ErrorAsync(() => caller.SubscribeAsync("nope", ct)).ConfigureAwait(false)).ErrorCode);
            TestAssert.Equal(A2AErrorCode.TaskNotCancelable, (await ErrorAsync(() => caller.CancelAsync(id, ct)).ConfigureAwait(false)).ErrorCode);
            A2AProtocolException hidden = await ErrorAsync(() => caller.SendAsync(A2ABindingFixture.Request("fail"), ct)).ConfigureAwait(false);
            TestAssert.False(hidden.Message.Contains("secret", StringComparison.Ordinal), "Handler errors are generic: " + hidden.Message);
        }

        private static async Task ContextAsync(string target, CancellationToken ct)
        {
            A2ACallContext? seen = null;
            RecordingTaskStore store = new RecordingTaskStore();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                seen = context.Call;
                TestAssert.Equal("ann", context.Principal);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            await using A2AHostFixture fixture = await A2AHostFixture.StartAsync(target, A2AHostFixture.EndpointOf(agent, store), ct).ConfigureAwait(false);
            A2ATestCaller caller = fixture.CallerAs("ann", "acme/eu ü");
            caller.Http.DefaultRequestHeaders.TryAddWithoutValidation("x-region", "eu");
            await caller.SendAsync(A2ABindingFixture.Request("go"), ct).ConfigureAwait(false);

            TestAssert.NotNull(seen, "The agent ran.");
            TestAssert.Equal("ann", seen!.Principal);
            TestAssert.Equal("acme/eu ü", seen.Tenant);
            TestAssert.Equal("eu", seen.Headers["X-Region"]);
            TestAssert.Equal(fixture.Binding == "rest" ? "http+json" : fixture.Binding, seen.Binding);
            TestAssert.Equal("1.0", seen.ProtocolVersion);
            TestAssert.False(seen.IsHost, "A request is never the host.");
            TestAssert.True(store.Contexts.Count > 1 && store.Contexts.All(context => context.Principal == "ann" && context.Tenant == "acme/eu ü"), "Every store call has the context.");
        }

        private static async Task DisconnectAsync(string target, CancellationToken ct)
        {
            TaskCompletionSource<bool> release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await release.Task.WaitAsync(token).ConfigureAwait(false);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            A2AEndpoint endpoint = A2AHostFixture.EndpointOf(agent);
            await using A2AHostFixture fixture = await A2AHostFixture.StartAsync(target, endpoint, ct).ConfigureAwait(false);
            A2ATestCaller caller = fixture.CallerAs("ann");
            using CancellationTokenSource leave = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task<List<StreamResponse>> stream = caller.StreamAsync(A2ABindingFixture.Request("go"), leave.Token);
            string id = await TaskIdAsync(endpoint, ct).ConfigureAwait(false);
            leave.Cancel();
            try
            {
                await stream.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            release.SetResult(true);
            A2ATestCaller again = fixture.CallerAs("ann");
            await WaitAsync(async () => (await again.GetAsync(id, ct).ConfigureAwait(false)).Status.State == TaskState.Completed, "The task completes without its client.", ct).ConfigureAwait(false);
            await WaitAsync(() => Task.FromResult(A2AStreamSuites.CountOf(Notifier(endpoint), "_Channels", "Count") == 0), "No channel is left.", ct).ConfigureAwait(false);
        }

        private static async Task ResolvedByTenantAsync(string target, CancellationToken ct)
        {
            A2AAgent red = Agent("red");
            A2AAgent blue = Agent("blue");
            TenantResolver resolver = new TenantResolver(red, blue);
            await using A2AHostFixture fixture = await A2AHostFixture.StartAsync(target, new A2AEndpoint(resolver), ct).ConfigureAwait(false);
            TestAssert.Equal("red", (await fixture.CallerAs(null, "red").SendAsync(A2ABindingFixture.Request("go"), ct).ConfigureAwait(false)).Message!.Parts[0].Text);
            TestAssert.Equal("blue", (await fixture.CallerAs(null, "blue").SendAsync(A2ABindingFixture.Request("go"), ct).ConfigureAwait(false)).Message!.Parts[0].Text);
            int calls = resolver.Calls;
            TestAssert.Equal(2, calls, "The resolver is asked once per request.");
            await TestAssert.ThrowsAsync<Exception>(() => fixture.CallerAs(null, "green").SendAsync(A2ABindingFixture.Request("go"), ct), "An unknown tenant finds no agent.").ConfigureAwait(false);
        }

        private static async Task AgentsPathAsync(string target, CancellationToken ct)
        {
            A2AAgentRegistry registry = new A2AAgentRegistry().Add(Agent("red")).Add(Agent("blue one"));
            A2AEndpoint endpoint = new A2AEndpoint(registry) { AgentsPath = "/agents" };
            await using A2AHostFixture fixture = await A2AHostFixture.StartAsync(target, endpoint, ct).ConfigureAwait(false);
            A2ATestCaller red = fixture.CallerAs(null, path: "/agents/red");
            A2ATestCaller blue = fixture.CallerAs(null, "acme", "/agents/blue%20one");
            TestAssert.Equal("red", (await red.SendAsync(A2ABindingFixture.Request("go"), ct).ConfigureAwait(false)).Message!.Parts[0].Text);
            TestAssert.Equal("blue one", (await blue.SendAsync(A2ABindingFixture.Request("go"), ct).ConfigureAwait(false)).Message!.Parts[0].Text);

            using A2ACardResolver cards = new A2ACardResolver(red.Http);
            TestAssert.Equal("red", (await cards.GetAgentCardAsync(red.BaseUrl, ct).ConfigureAwait(false)).Name);
            TestAssert.True(endpoint.IsPublicCardRequest("GET", "/agents/red/.well-known/agent-card.json"), "An agent's card is public.");
            TestAssert.False(endpoint.IsPublicCardRequest("POST", "/agents/red/.well-known/agent-card.json"), "Only GET is.");
            TestAssert.False(endpoint.IsPublicCardRequest("GET", "/agents/red/tasks"), "Tasks are not.");

            // Unknown agents answer like unknown paths.
            string[] missing = { "/agents/green/tasks", "/agents/green/.well-known/agent-card.json", "/agents/green/nothing", "/nothing", "/tasks" };
            string? first = null;
            foreach (string path in missing)
            {
                using HttpResponseMessage response = await red.Http.GetAsync(fixture.BaseUrl + path, ct).ConfigureAwait(false);
                string answer = (int)response.StatusCode + " " + await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                first ??= answer;
                TestAssert.Equal("404 Not found", answer, path + ": " + answer);
            }

            using HttpResponseMessage rpc = await red.Http.PostAsync(fixture.BaseUrl + "/agents/green/a2a", Body("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ListTasks\"}"), ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.NotFound, rpc.StatusCode);
        }

        private static async Task CardAsync(string target, CancellationToken ct)
        {
            await using A2AHostFixture fixture = await A2AHostFixture.StartAsync(target, A2AHostFixture.EndpointOf(Worker()), ct).ConfigureAwait(false);
            using A2ACardResolver cards = new A2ACardResolver(fixture.CallerAs(null).Http);
            A2ACardFetchResult first = await cards.FetchAgentCardAsync(fixture.BaseUrl, token: ct).ConfigureAwait(false);
            TestAssert.True(first.ETag != null && first.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(4) && !first.IsNotModified, "The first answer has an ETag and an expiry.");
            TestAssert.True(first.Json.Contains("Binding Test Agent", StringComparison.Ordinal), "The raw JSON is kept.");
            A2ACardFetchResult second = await cards.FetchAgentCardAsync(fixture.BaseUrl, first, ct).ConfigureAwait(false);
            TestAssert.True(second.IsNotModified && ReferenceEquals(second.Json, first.Json), "The second answer is 304 and keeps the card.");
        }

        private static async Task TenantPathsAsync(CancellationToken ct)
        {
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(Worker());
            using HttpClient http = new HttpClient(new EndpointHttpHandler(endpoint)) { BaseAddress = new Uri("http://endpoint.test") };
            string send = "{\"message\":{\"role\":\"ROLE_USER\",\"messageId\":\"m\",\"parts\":[{\"text\":\"ask\"}]}TENANT}";

            using HttpResponseMessage created = await http.PostAsync("/acme/message:send", Body(send.Replace("TENANT", ",\"tenant\":\"acme\"")), ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.OK, created.StatusCode, await created.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            using JsonDocument task = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            string id = task.RootElement.GetProperty("task").GetProperty("id").GetString()!;

            foreach (string path in new[] { "/acme/tasks/" + id, "/acme/tasks", $"/acme/tasks/{id}/pushNotificationConfigs", $"/tasks/{id}?tenant=acme" })
            {
                using HttpResponseMessage found = await http.GetAsync(path, ct).ConfigureAwait(false);
                TestAssert.Equal(HttpStatusCode.OK, found.StatusCode, path);
            }

            foreach (string path in new[] { "/tasks/" + id, "/other/tasks/" + id })
            {
                using HttpResponseMessage hidden = await http.GetAsync(path, ct).ConfigureAwait(false);
                TestAssert.Equal(HttpStatusCode.NotFound, hidden.StatusCode, path + " does not show another tenant's task.");
            }

            using HttpResponseMessage conflict = await http.PostAsync("/acme/message:send", Body(send.Replace("TENANT", ",\"tenant\":\"other\"")), ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.BadRequest, conflict.StatusCode);
            using HttpResponseMessage canceled = await http.PostAsync($"/acme/tasks/{id}:cancel", Body(""), ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.OK, canceled.StatusCode);
        }

        private static async Task SharedEndpointAsync(CancellationToken ct)
        {
            AppContext.SetSwitch("System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(Worker());
            int port = TestPorts.GetFreePort();
            int grpcPort = TestPorts.GetFreePort();
            string id;
            using (A2AHttpServer http = new A2AHttpServer(endpoint, "localhost", port))
            using (A2AGrpcServer grpc = new A2AGrpcServer(endpoint, "localhost", grpcPort))
            {
                await http.StartAsync(ct).ConfigureAwait(false);
                await grpc.StartAsync(ct).ConfigureAwait(false);
                using A2AClient rpcClient = new A2AClient($"http://localhost:{port}/a2a");
                using A2AGrpcClient grpcClient = new A2AGrpcClient($"http://localhost:{grpcPort}");
                SendMessageResponse sent = await rpcClient.SendMessageAsync(A2ABindingFixture.Request("wait", returnImmediately: true), ct).ConfigureAwait(false);
                id = sent.Task!.Id;
                TestAssert.Equal(id, (await grpcClient.GetTaskAsync(new GetTaskRequest { Id = id }, ct).ConfigureAwait(false)).Id, "Both servers see the task.");
            }

            AgentTask after = await endpoint.GetTaskAsync(new GetTaskRequest { Id = id }, token: ct).ConfigureAwait(false);
            TestAssert.False(after.Status.State == TaskState.Failed || after.Status.State == TaskState.Canceled, "The task goes on after the servers stopped.");
            TestAssert.Equal(TaskState.Canceled, (await endpoint.CancelTaskAsync(new CancelTaskRequest { Id = id }, token: ct).ConfigureAwait(false)).Status.State);
        }

        private static async Task InProcessAsync(CancellationToken ct)
        {
            A2AEndpoint? endpoint = null;
            int visible = -1;
            string? otherTask = null;
            bool found = true;
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                if (context.Message.Parts[0].Text == "look")
                {
                    visible = (await endpoint!.ListTasksAsync(new ListTasksRequest(), token: token).ConfigureAwait(false)).TotalSize;
                    try
                    {
                        await endpoint.GetTaskAsync(new GetTaskRequest { Id = otherTask! }, token: token).ConfigureAwait(false);
                    }
                    catch (A2AProtocolException)
                    {
                        found = false;
                    }
                }

                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            using (endpoint = A2AHostFixture.EndpointOf(agent))
            {
                A2ACallContext ann = new A2ACallContext { Caller = A2AHostFixture.Authenticate("ann") };
                A2ACallContext bob = new A2ACallContext { Caller = A2AHostFixture.Authenticate("bob") };
                otherTask = (await endpoint.SendMessageAsync(A2ABindingFixture.Request("go"), ann, ct).ConfigureAwait(false)).Task!.Id;
                await endpoint.SendMessageAsync(A2ABindingFixture.Request("look"), bob, ct).ConfigureAwait(false);
                TestAssert.Equal(0, visible, "The agent sees what its caller sees.");
                TestAssert.False(found, "It cannot read another caller's task by accident.");
                TestAssert.Equal(2, (await endpoint.ListTasksAsync(new ListTasksRequest(), token: ct).ConfigureAwait(false)).TotalSize, "The host sees everything.");
                TestAssert.Equal(1, (await endpoint.ListTasksAsync(new ListTasksRequest(), bob, ct).ConfigureAwait(false)).TotalSize);
            }
        }

        private static async Task RequestRulesAsync(CancellationToken ct)
        {
            A2AEndpoint endpoint = A2AHostFixture.EndpointOf(Worker());
            await TestAssert.ThrowsAsync<ArgumentNullException>(() => endpoint.HandleAsync(null!, ct), "Null is refused.").ConfigureAwait(false);
            await TestAssert.ThrowsAsync<ArgumentException>(() => endpoint.HandleAsync(new A2AEndpointRequest { Caller = new AuthenticationResult { IsAuthenticated = false } }, ct), "A failed caller is refused.").ConfigureAwait(false);

            string id = (await endpoint.SendMessageAsync(A2ABindingFixture.Request("ask"), token: ct).ConfigureAwait(false)).Task!.Id;
            TestAssert.Equal(404, await StatusAsync(endpoint, "GET", $"/tasks/{id}:cancel", "", ct).ConfigureAwait(false), "GET must not cancel.");
            TestAssert.Equal(TaskState.InputRequired, (await endpoint.GetTaskAsync(new GetTaskRequest { Id = id }, token: ct).ConfigureAwait(false)).Status.State);
            TestAssert.Equal(405, await StatusAsync(endpoint, "GET", "/a2a", "", ct).ConfigureAwait(false));
            TestAssert.Equal(404, await StatusAsync(endpoint, "GET", "/", "", ct).ConfigureAwait(false));
            TestAssert.Equal(404, await StatusAsync(endpoint, "PUT", "/message:send", "{}", ct).ConfigureAwait(false));
            TestAssert.Equal(400, await StatusAsync(endpoint, "POST", "/message:send", "{", ct).ConfigureAwait(false));
            endpoint.MaxRequestBodySize = 4096;
            TestAssert.Equal(413, await StatusAsync(endpoint, "POST", "/message:send", new string(' ', 5000), ct).ConfigureAwait(false));
            TestAssert.Equal(413, await StatusAsync(endpoint, "POST", "/a2a", new string(' ', 5000), ct).ConfigureAwait(false));

            endpoint.Dispose();
            endpoint.Dispose();
            await TestAssert.ThrowsAsync<ObjectDisposedException>(() => endpoint.HandleAsync(new A2AEndpointRequest(), ct), "A disposed endpoint refuses requests.").ConfigureAwait(false);
            await TestAssert.ThrowsAsync<ObjectDisposedException>(() => endpoint.ListTasksAsync(new ListTasksRequest(), token: ct), "And calls.").ConfigureAwait(false);
        }

        private static async Task RegistryAsync(CancellationToken ct)
        {
            A2AAgentRegistry registry = new A2AAgentRegistry();
            using A2AEndpoint endpoint = new A2AEndpoint(registry);
            A2ACallContext red = new A2ACallContext { AgentId = "red" };
            await TestAssert.ThrowsAsync<A2AProtocolException>(() => endpoint.ListTasksAsync(new ListTasksRequest(), red, ct), "There is no agent yet.").ConfigureAwait(false);
            registry.Add(Agent("red"));
            TestAssert.Throws<ArgumentException>(() => registry.Add(Agent("red")), "An ID is used once.");
            TestAssert.Equal("red", String.Join(",", registry.Agents.Select(agent => agent.Id)));
            await endpoint.ListTasksAsync(new ListTasksRequest(), red, ct).ConfigureAwait(false);
            TestAssert.True(registry.Remove("red") && !registry.Remove("red"), "An agent is removed once.");
            await TestAssert.ThrowsAsync<A2AProtocolException>(() => endpoint.ListTasksAsync(new ListTasksRequest(), red, ct), "The agent is gone.").ConfigureAwait(false);
        }

        private static async Task ExtendedCardAsync(CancellationToken ct)
        {
            A2AAgent agent = Agent("red");
            agent.ExtendedCardSelector = context => context.Principal == null ? null : new AgentCard { Name = "For " + context.Principal };
            using A2AEndpoint endpoint = new A2AEndpoint(agent);
            TestAssert.Equal("For ann", (await endpoint.GetExtendedAgentCardAsync(null, new A2ACallContext { Caller = A2AHostFixture.Authenticate("ann") }, ct).ConfigureAwait(false)).Name);
            A2AProtocolException none = await ErrorAsync(() => endpoint.GetExtendedAgentCardAsync(null, new A2ACallContext(), ct)).ConfigureAwait(false);
            TestAssert.Equal(A2AErrorCode.ExtendedAgentCardNotConfigured, none.ErrorCode);
        }

        private static async Task DisposeCancelsAsync(CancellationToken ct)
        {
            TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                started.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                }
                finally
                {
                    canceled.TrySetResult(true);
                }
            });
            foreach (bool immediate in new[] { false, true })
            {
                started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                A2AEndpoint endpoint = A2AHostFixture.EndpointOf(agent);
                Task send = endpoint.SendMessageAsync(A2ABindingFixture.Request("go", returnImmediately: immediate), token: ct);
                await started.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                endpoint.Dispose();
                await canceled.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                if (!immediate) await TestAssert.ThrowsAsync<OperationCanceledException>(() => send, "The waiting caller is told.").ConfigureAwait(false);
            }
        }

        private static Task ServerWithResolverAsync(CancellationToken ct)
        {
            using A2AEndpoint endpoint = new A2AEndpoint(new A2AAgentRegistry());
            using A2AHttpServer http = new A2AHttpServer(endpoint, "localhost", TestPorts.GetFreePort());
            using A2AGrpcServer grpc = new A2AGrpcServer(endpoint, "localhost", TestPorts.GetFreePort());
            TestAssert.True(ReferenceEquals(endpoint, http.Endpoint) && ReferenceEquals(endpoint, grpc.Endpoint), "The servers expose the endpoint.");
            TestAssert.Throws<InvalidOperationException>(() => http.AgentCard.ToString(), "There is no single card.");
            TestAssert.Throws<InvalidOperationException>(() => grpc.RegisterHandler(Worker()), "There is no single handler.");
            TestAssert.Throws<ArgumentNullException>(() => new A2AHttpServer(null!, "localhost", 1), "The endpoint is required.");
            TestAssert.Throws<ArgumentNullException>(() => new A2AGrpcServer(null!, "localhost", 1), "The endpoint is required.");
            return Task.CompletedTask;
        }

        private static A2AAgent Agent(string id)
        {
            AgentCard card = A2ABindingFixture.CreateCard("https://agent.example.com/" + Uri.EscapeDataString(id));
            card.Name = id;
            return new A2AAgent(id, card, new ScriptedAgent(async (context, queue, updater, token) =>
                await updater.ReturnMessageAsync(new Message { Role = Role.Agent, MessageId = "r", Parts = new List<Part> { Part.FromText(id) } }, token).ConfigureAwait(false)));
        }

        private static StringContent Body(string json) => new StringContent(json, Encoding.UTF8, "application/json");

        private static async Task<int> StatusAsync(A2AEndpoint endpoint, string method, string path, string body, CancellationToken ct)
        {
            A2AEndpointRequest request = new A2AEndpointRequest { Method = method, Path = path, Body = new MemoryStream(Encoding.UTF8.GetBytes(body)) };
            await using A2AEndpointResponse response = await endpoint.HandleAsync(request, ct).ConfigureAwait(false);
            return response.StatusCode;
        }

        private static object Notifier(A2AEndpoint endpoint)
        {
            return endpoint.GetType().GetField("_Notifier", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(endpoint)!;
        }

        internal static async Task<string> TaskIdAsync(A2AEndpoint endpoint, CancellationToken ct)
        {
            string? id = null;
            await WaitAsync(
                async () =>
                {
                    id = (await endpoint.ListTasksAsync(new ListTasksRequest(), token: ct).ConfigureAwait(false)).Tasks.FirstOrDefault()?.Id;
                    return id != null;
                },
                "A task is saved.",
                ct).ConfigureAwait(false);
            return id!;
        }

        internal static async Task WaitAsync(Func<Task<bool>> condition, string message, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (!await condition().ConfigureAwait(false))
            {
                TestAssert.True(DateTime.UtcNow < deadline, message);
                await Task.Delay(20, ct).ConfigureAwait(false);
            }
        }

        internal static async Task<A2AProtocolException> ErrorAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (A2AProtocolException ex)
            {
                return ex;
            }

            throw new InvalidOperationException("Expected an A2A error.");
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "a2a", "a2a-hosts" });
        }
    }
}
