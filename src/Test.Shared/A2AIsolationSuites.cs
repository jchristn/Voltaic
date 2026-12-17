namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;
    using Voltaic.A2A;
    using Voltaic.Core;

    /// <summary>
    /// One caller cannot see, change, or learn of another caller's tasks, by any operation on any host.
    /// </summary>
    public static class A2AIsolationSuites
    {
        /// <summary>
        /// Cases.
        /// </summary>
        public static TestSuiteDescriptor Cases()
        {
            const string suiteId = "A2A.Isolation";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (string target in A2AHostFixture.Targets)
            {
                cases.Add(Case(suiteId, $"Principals-{target}", $"Another caller's task looks exactly like one that does not exist, for every operation on {target}", ct => HiddenAsync(target, false, ct)));
                cases.Add(Case(suiteId, $"Tenants-{target}", $"Another tenant's task looks exactly like one that does not exist, for every operation on {target}", ct => HiddenAsync(target, true, ct)));
            }

            cases.Add(Case(suiteId, "IdenticalBytes", "The HTTP answers for a hidden and a missing task are byte for byte the same", IdenticalBytesAsync));
            cases.Add(Case(suiteId, "Lists", "Lists, their totals, and their page tokens cover the caller's own tasks only", ListsAsync));
            cases.Add(Case(suiteId, "Unscoped", "With ScopeToPrincipal false every caller sees every task, and tenants stay apart", UnscopedAsync));
            cases.Add(Case(suiteId, "Anonymous", "Anonymous callers share their tasks and see nobody else's", AnonymousAsync));
            cases.Add(Case(suiteId, "SameTaskId", "The same task ID in two scopes is two tasks, with their own events and push settings", SameTaskIdAsync));
            cases.Add(Case(suiteId, "StoreDirectly", "The store without a context acts for the application; with one it is scoped", StoreDirectlyAsync));
            cases.Add(Case(suiteId, "PushStore", "The in-memory push store keeps agents and tasks apart", PushStoreAsync));
            return new TestSuiteDescriptor(suiteId, "A2A task isolation", cases);
        }

        private static async Task HiddenAsync(string target, bool byTenant, CancellationToken ct)
        {
            int runs = 0;
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                Interlocked.Increment(ref runs);
                await updater.UpdateStatusAsync(TaskState.InputRequired, token: token).ConfigureAwait(false);
            });
            await using A2AHostFixture fixture = await A2AHostFixture.StartAsync(target, A2AHostFixture.EndpointOf(agent), ct).ConfigureAwait(false);
            A2ATestCaller owner = fixture.CallerAs("ann", byTenant ? "acme" : null);
            A2ATestCaller other = fixture.CallerAs(byTenant ? "ann" : "bob", byTenant ? "other" : null);
            string id = (await owner.SendAsync(A2ABindingFixture.Request("go"), ct).ConfigureAwait(false)).Task!.Id;
            await owner.CreatePushAsync(id, "https://hooks.example.com/a", ct).ConfigureAwait(false);

            List<Func<string, Task>> operations = new List<Func<string, Task>>
            {
                task => other.GetAsync(task, ct),
                task => other.CancelAsync(task, ct),
                task => other.SubscribeAsync(task, ct),
                task => other.SendAsync(A2ABindingFixture.Request("more", task), ct),
                task => other.StreamAsync(A2ABindingFixture.Request("more", task), ct),
                task => other.CreatePushAsync(task, "https://hooks.example.com/b", ct),
                task => other.GetPushAsync(task, ct),
                task => other.ListPushAsync(task, ct),
                task => other.DeletePushAsync(task, ct)
            };
            string missing = Guid.NewGuid().ToString("N");
            for (int i = 0; i < operations.Count; i++)
            {
                A2AProtocolException hidden = await A2AHostSuites.ErrorAsync(() => operations[i](id)).ConfigureAwait(false);
                A2AProtocolException absent = await A2AHostSuites.ErrorAsync(() => operations[i](missing)).ConfigureAwait(false);
                TestAssert.Equal(A2AErrorCode.TaskNotFound, hidden.ErrorCode, $"Operation {i}: {hidden.ErrorCode} {hidden.Message}");
                TestAssert.Equal(absent.Message.Replace(missing, "ID"), hidden.Message.Replace(id, "ID"), $"Operation {i} tells them apart: '{hidden.Message}' and '{absent.Message}'.");
            }

            TestAssert.Equal(0, (await other.ListAsync(ct).ConfigureAwait(false)).TotalSize);
            TestAssert.Equal(1, runs, "The agent never ran for the other caller.");
            TestAssert.Equal(TaskState.InputRequired, (await owner.GetAsync(id, ct).ConfigureAwait(false)).Status.State, "The owner's task is untouched.");
            TestAssert.Equal("https://hooks.example.com/a", (await owner.GetPushAsync(id, ct).ConfigureAwait(false)).PushNotificationConfig.Url);
        }

        private static async Task IdenticalBytesAsync(CancellationToken ct)
        {
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(A2AHostSuites.Worker());
            string id = (await endpoint.SendMessageAsync(A2ABindingFixture.Request("ask"), new A2ACallContext { Caller = A2AHostFixture.Authenticate("ann") }, ct).ConfigureAwait(false)).Task!.Id;
            string missing = Guid.NewGuid().ToString("N");
            using HttpClient http = new HttpClient(new EndpointHttpHandler(endpoint)) { BaseAddress = new Uri("http://endpoint.test") };
            http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer bob");
            string[] requests =
            {
                "GET /tasks/ID", "POST /tasks/ID:cancel", "POST /tasks/ID:subscribe", "GET /tasks/ID/pushNotificationConfigs", "GET /tasks/ID/pushNotificationConfigs/c1",
                "DELETE /tasks/ID/pushNotificationConfigs/c1", "RPC GetTask", "RPC CancelTask", "RPC SubscribeToTask"
            };
            foreach (string request in requests)
            {
                string hidden = await AnswerAsync(http, request, id, ct).ConfigureAwait(false);
                string absent = await AnswerAsync(http, request, missing, ct).ConfigureAwait(false);
                TestAssert.Equal(absent.Replace(missing, "ID"), hidden.Replace(id, "ID"), $"{request}: '{hidden}' and '{absent}'");
            }
        }

        private static async Task<string> AnswerAsync(HttpClient http, string request, string id, CancellationToken ct)
        {
            string[] parts = request.Split(' ');
            bool isRpc = parts[0] == "RPC";
            using HttpRequestMessage message = new HttpRequestMessage(isRpc ? HttpMethod.Post : new HttpMethod(parts[0]), isRpc ? "/a2a" : parts[1].Replace("ID", id));
            if (isRpc) message.Content = new StringContent($"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"{parts[1]}\",\"params\":{{\"id\":\"{id}\"}}}}", Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await http.SendAsync(message, ct).ConfigureAwait(false);
            return (int)response.StatusCode + " " + response.Content.Headers + await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }

        private static async Task ListsAsync(CancellationToken ct)
        {
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(A2AHostSuites.Worker());
            A2ACallContext ann = new A2ACallContext { Caller = A2AHostFixture.Authenticate("ann") };
            A2ACallContext bob = new A2ACallContext { Caller = A2AHostFixture.Authenticate("bob") };
            for (int i = 0; i < 3; i++)
            {
                await endpoint.SendMessageAsync(A2ABindingFixture.Request("ask"), ann, ct).ConfigureAwait(false);
                await endpoint.SendMessageAsync(A2ABindingFixture.Request("ask"), bob, ct).ConfigureAwait(false);
            }

            HashSet<string> seen = new HashSet<string>();
            string? page = null;
            do
            {
                ListTasksResponse tasks = await endpoint.ListTasksAsync(new ListTasksRequest { PageSize = 2, PageToken = page }, ann, ct).ConfigureAwait(false);
                TestAssert.Equal(3, tasks.TotalSize);
                foreach (AgentTask task in tasks.Tasks) TestAssert.True(seen.Add(task.Id), "Each task is listed once.");
                page = tasks.NextPageToken;
            }
            while (!String.IsNullOrEmpty(page));
            TestAssert.Equal(3, seen.Count);
            foreach (string id in seen) await endpoint.GetTaskAsync(new GetTaskRequest { Id = id }, ann, ct).ConfigureAwait(false);
        }

        private static async Task UnscopedAsync(CancellationToken ct)
        {
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(A2AHostSuites.Worker(), new InMemoryA2ATaskStore { ScopeToPrincipal = false });
            A2ACallContext ann = new A2ACallContext { Caller = A2AHostFixture.Authenticate("ann"), Tenant = "acme" };
            string id = (await endpoint.SendMessageAsync(A2ABindingFixture.Request("ask"), ann, ct).ConfigureAwait(false)).Task!.Id;
            AgentTask seen = await endpoint.GetTaskAsync(new GetTaskRequest { Id = id }, new A2ACallContext { Caller = A2AHostFixture.Authenticate("bob"), Tenant = "acme" }, ct).ConfigureAwait(false);
            TestAssert.Equal(id, seen.Id);
            await TestAssert.ThrowsAsync<A2AProtocolException>(() => endpoint.GetTaskAsync(new GetTaskRequest { Id = id }, new A2ACallContext { Caller = A2AHostFixture.Authenticate("ann") }, ct), "No tenant is a tenant of its own.").ConfigureAwait(false);
        }

        private static async Task AnonymousAsync(CancellationToken ct)
        {
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(A2AHostSuites.Worker());
            A2ACallContext nobody = new A2ACallContext();
            A2ACallContext ann = new A2ACallContext { Caller = A2AHostFixture.Authenticate("ann") };
            await endpoint.SendMessageAsync(A2ABindingFixture.Request("ask"), nobody, ct).ConfigureAwait(false);
            await endpoint.SendMessageAsync(A2ABindingFixture.Request("ask"), ann, ct).ConfigureAwait(false);
            TestAssert.Equal(1, (await endpoint.ListTasksAsync(new ListTasksRequest(), new A2ACallContext(), ct).ConfigureAwait(false)).TotalSize);
            TestAssert.Equal(1, (await endpoint.ListTasksAsync(new ListTasksRequest(), ann, ct).ConfigureAwait(false)).TotalSize);
        }

        private static async Task SameTaskIdAsync(CancellationToken ct)
        {
            InMemoryA2ATaskStore store = new InMemoryA2ATaskStore();
            A2ACallContext red = new A2ACallContext { AgentId = "red" };
            A2ACallContext blue = new A2ACallContext { AgentId = "blue" };
            A2AAgentRegistry registry = new A2AAgentRegistry();
            foreach (string name in new[] { "red", "blue" })
            {
                AgentCard card = A2ABindingFixture.CreateCard("https://agent.example.com");
                registry.Add(new A2AAgent(name, card, A2AHostSuites.Worker(), store));
                await store.SaveTaskAsync("t", new AgentTask { Id = "t", ContextId = name, Status = new Voltaic.A2A.TaskStatus { State = TaskState.InputRequired } }, new A2ACallContext { AgentId = name }, ct).ConfigureAwait(false);
            }

            using A2AEndpoint endpoint = new A2AEndpoint(registry);
            TestAssert.Equal("red", (await endpoint.GetTaskAsync(new GetTaskRequest { Id = "t" }, red, ct).ConfigureAwait(false)).ContextId);
            IAsyncEnumerator<StreamResponse> other = endpoint.SubscribeToTaskAsync(new SubscribeToTaskRequest { Id = "t" }, blue, ct).GetAsyncEnumerator(ct);
            await using (other.ConfigureAwait(false))
            {
                TestAssert.True(await other.MoveNextAsync().ConfigureAwait(false), "The subscription starts.");
                TestAssert.Equal("blue", other.Current.Task!.ContextId);
                await endpoint.CancelTaskAsync(new CancelTaskRequest { Id = "t" }, red, ct).ConfigureAwait(false);
                TestAssert.Equal(TaskState.InputRequired, (await endpoint.GetTaskAsync(new GetTaskRequest { Id = "t" }, blue, ct).ConfigureAwait(false)).Status.State);
                ValueTask<bool> next = other.MoveNextAsync();
                TestAssert.False(next.IsCompleted, "The other agent's event is not delivered here.");
                await endpoint.CancelTaskAsync(new CancelTaskRequest { Id = "t" }, blue, ct).ConfigureAwait(false);
                TestAssert.True(await next.ConfigureAwait(false) && other.Current.StatusUpdate!.Status.State == TaskState.Canceled, "Its own is.");
            }
        }

        private static async Task StoreDirectlyAsync(CancellationToken ct)
        {
            InMemoryA2ATaskStore store = new InMemoryA2ATaskStore();
            A2ACallContext ann = new A2ACallContext { Caller = A2AHostFixture.Authenticate("ann") };
            A2ACallContext bob = new A2ACallContext { Caller = A2AHostFixture.Authenticate("bob") };
            await store.SaveTaskAsync("t", new AgentTask { Id = "t" }, ann, ct).ConfigureAwait(false);
            TestAssert.NotNull(await store.GetTaskAsync("t", ann, ct).ConfigureAwait(false), "The owner sees it.");
            TestAssert.Null(await store.GetTaskAsync("t", bob, ct).ConfigureAwait(false), "Others do not.");
            TestAssert.NotNull(await store.GetTaskAsync("t", ct).ConfigureAwait(false), "The application does.");
            await store.DeleteTaskAsync("t", bob, ct).ConfigureAwait(false);
            TestAssert.NotNull(await store.GetTaskAsync("t", ann, ct).ConfigureAwait(false), "Others cannot delete it.");
            await store.DeleteTaskAsync("t", ct).ConfigureAwait(false);
            TestAssert.Null(await store.GetTaskAsync("t", ann, ct).ConfigureAwait(false), "The application can.");

            // A store written for an earlier version has no scoped methods; the defaults call the ones it has.
            IA2ATaskStore old = new SlowTaskStore(0);
            await old.SaveTaskAsync("t", new AgentTask { Id = "t" }, ann, ct).ConfigureAwait(false);
            TestAssert.NotNull(await old.GetTaskAsync("t", bob, ct).ConfigureAwait(false), "An older store keeps working, unscoped.");
            TestAssert.Equal(1, (await old.ListTasksAsync(new ListTasksRequest(), bob, ct).ConfigureAwait(false)).TotalSize);
            TestAssert.Null(await old.ClaimMessageAsync("m", "t", ann, ct).ConfigureAwait(false), "It grants every claim.");
            await old.ReleaseMessageAsync("m", "t", ann, ct).ConfigureAwait(false);
            await old.DeleteTaskAsync("t", ann, ct).ConfigureAwait(false);
        }

        private static async Task PushStoreAsync(CancellationToken ct)
        {
            InMemoryA2APushConfigStore store = new InMemoryA2APushConfigStore();
            A2ACallContext here = new A2ACallContext { AgentId = "red", Tenant = "acme" };
            TaskPushNotificationConfig config = new TaskPushNotificationConfig { Id = "c", TaskId = "t", PushNotificationConfig = new PushNotificationConfig { Url = "https://a.example.com" } };
            await store.SaveAsync(config, here, ct).ConfigureAwait(false);
            TestAssert.Equal("https://a.example.com", (await store.GetAsync("t", "c", here, ct).ConfigureAwait(false))!.PushNotificationConfig.Url);
            A2ACallContext other = new A2ACallContext { AgentId = "blue", Tenant = "acme" };
            TestAssert.Null(await store.GetAsync("t", "c", other, ct).ConfigureAwait(false), "Another agent does not see it.");
            TestAssert.Null(await store.GetAsync("u", "c", here, ct).ConfigureAwait(false), "Nor is it on another task.");
            await store.DeleteAsync("t", "c", other, ct).ConfigureAwait(false);
            TestAssert.Equal(1, (await store.ListAsync("t", here, ct).ConfigureAwait(false)).Count, "Another agent cannot delete it.");

            await store.DeleteAsync("t", "c", here, ct).ConfigureAwait(false);
            TestAssert.Equal(0, (await store.ListAsync("t", here, ct).ConfigureAwait(false)).Count);
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "a2a", "a2a-isolation" });
        }
    }
}
