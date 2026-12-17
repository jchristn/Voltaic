namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;
    using Voltaic.A2A;

    /// <summary>
    /// With <see cref="A2AEndpoint.DeduplicateMessages"/> a message that is sent twice runs the agent once.
    /// </summary>
    public static class A2ADeduplicationSuites
    {
        /// <summary>
        /// Cases.
        /// </summary>
        public static TestSuiteDescriptor Cases()
        {
            const string suiteId = "A2A.Deduplication";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (string target in A2AHostFixture.Targets)
            {
                cases.Add(Case(suiteId, $"Repeat-{target}", $"A repeated message returns the first one's task and does not run the agent on {target}", ct => RepeatAsync(target, ct)));
            }

            cases.Add(Case(suiteId, "OffByDefault", "Without the option every message runs", OffByDefaultAsync));
            cases.Add(Case(suiteId, "Concurrent", "Fifty copies at once run the agent once", ConcurrentAsync));
            cases.Add(Case(suiteId, "RunningStream", "A streaming repeat of a running message gets the task, then its remaining events", RunningStreamAsync));
            cases.Add(Case(suiteId, "Continuation", "A repeated message to an existing task is not added twice", ContinuationAsync));
            cases.Add(Case(suiteId, "Scopes", "Another caller, tenant, or message ID is another message", ScopesAsync));
            cases.Add(Case(suiteId, "FailureIsRetried", "A message whose agent failed before it saved a task can be sent again", FailureAsync));
            cases.Add(Case(suiteId, "MessageAnswer", "A repeat of a message that was answered without a task is refused and does not run", MessageAnswerAsync));
            cases.Add(Case(suiteId, "StoreAcrossEndpoints", "Two endpoints on one store run a message once", AcrossEndpointsAsync));
            cases.Add(Case(suiteId, "ClaimLimit", "The in-memory store forgets the oldest claims above its limit", ClaimLimitAsync));
            return new TestSuiteDescriptor(suiteId, "A2A message deduplication", cases);
        }

        private static async Task RepeatAsync(string target, CancellationToken ct)
        {
            int runs = 0;
            A2AEndpoint endpoint = A2AHostFixture.EndpointOf(Counter(() => Interlocked.Increment(ref runs)));
            endpoint.DeduplicateMessages = true;
            await using A2AHostFixture fixture = await A2AHostFixture.StartAsync(target, endpoint, ct).ConfigureAwait(false);
            A2ATestCaller caller = fixture.CallerAs("ann");
            AgentTask first = (await caller.SendAsync(Request("m1"), ct).ConfigureAwait(false)).Task!;
            AgentTask second = (await caller.SendAsync(Request("m1"), ct).ConfigureAwait(false)).Task!;
            TestAssert.Equal(first.Id, second.Id);
            TestAssert.Equal(TaskState.Completed, second.Status.State);
            List<StreamResponse> stream = await caller.StreamAsync(Request("m1"), ct).ConfigureAwait(false);
            TestAssert.Equal(first.Id, stream.Single().Task!.Id, "A repeated stream has the task and ends.");
            TestAssert.Equal(1, runs);
            AgentTask next = (await caller.SendAsync(Request("m2"), ct).ConfigureAwait(false)).Task!;
            TestAssert.True(next.Id != first.Id && runs == 2, "Another message runs.");
        }

        private static async Task OffByDefaultAsync(CancellationToken ct)
        {
            int runs = 0;
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(Counter(() => Interlocked.Increment(ref runs)));
            await endpoint.SendMessageAsync(Request("m"), token: ct).ConfigureAwait(false);
            await endpoint.SendMessageAsync(Request("m"), token: ct).ConfigureAwait(false);
            TestAssert.Equal(2, runs);
        }

        private static async Task ConcurrentAsync(CancellationToken ct)
        {
            int runs = 0;
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                Interlocked.Increment(ref runs);
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await Task.Delay(100, token).ConfigureAwait(false);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(agent, new SlowTaskStore(5));
            using A2AEndpoint memory = A2AHostFixture.EndpointOf(agent);
            foreach (A2AEndpoint tested in new[] { endpoint, memory })
            {
                runs = 0;
                tested.DeduplicateMessages = true;
                SendMessageResponse[] answers = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => tested.SendMessageAsync(Request("m"), token: ct), ct))).ConfigureAwait(false);
                TestAssert.Equal(1, answers.Select(answer => answer.Task!.Id).Distinct().Count());
                TestAssert.Equal(1, runs);
            }
        }

        private static async Task RunningStreamAsync(CancellationToken ct)
        {
            int runs = 0;
            TaskCompletionSource<bool> finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                Interlocked.Increment(ref runs);
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await finish.Task.WaitAsync(token).ConfigureAwait(false);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(agent);
            endpoint.DeduplicateMessages = true;
            Task<SendMessageResponse> first = endpoint.SendMessageAsync(Request("m"), token: ct);
            string id = await A2AHostSuites.TaskIdAsync(endpoint, ct).ConfigureAwait(false);
            IAsyncEnumerator<StreamResponse> repeat = endpoint.SendStreamingMessageAsync(Request("m"), token: ct).GetAsyncEnumerator(ct);
            await using (repeat.ConfigureAwait(false))
            {
                TestAssert.True(await repeat.MoveNextAsync().ConfigureAwait(false) && repeat.Current.Task!.Id == id, "The task comes first.");
                finish.SetResult(true);
                TestAssert.True(await repeat.MoveNextAsync().ConfigureAwait(false) && repeat.Current.StatusUpdate!.Status.State == TaskState.Completed, "Then the remaining events.");
                TestAssert.False(await repeat.MoveNextAsync().ConfigureAwait(false), "Then the stream ends.");
            }

            TestAssert.Equal(id, (await first.ConfigureAwait(false)).Task!.Id);
            TestAssert.Equal(1, runs);
        }

        private static async Task ContinuationAsync(CancellationToken ct)
        {
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(A2AHostSuites.Worker());
            endpoint.DeduplicateMessages = true;
            string id = (await endpoint.SendMessageAsync(A2ABindingFixture.Request("ask"), token: ct).ConfigureAwait(false)).Task!.Id;
            for (int i = 0; i < 2; i++)
            {
                SendMessageRequest more = A2ABindingFixture.Request("ask again", id);
                more.Message.MessageId = "more";
                await endpoint.SendMessageAsync(more, token: ct).ConfigureAwait(false);
            }

            AgentTask task = await endpoint.GetTaskAsync(new GetTaskRequest { Id = id }, token: ct).ConfigureAwait(false);
            TestAssert.Equal(1, task.History!.Count(message => message.MessageId == "more"));
        }

        private static async Task ScopesAsync(CancellationToken ct)
        {
            int runs = 0;
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(Counter(() => Interlocked.Increment(ref runs)));
            endpoint.DeduplicateMessages = true;
            A2ACallContext[] callers =
            {
                new A2ACallContext(), new A2ACallContext { Tenant = "acme" }, new A2ACallContext { Caller = A2AHostFixture.Authenticate("ann") }, new A2ACallContext { Caller = A2AHostFixture.Authenticate("bob") }
            };
            foreach (A2ACallContext caller in callers.Concat(callers)) await endpoint.SendMessageAsync(Request("m"), caller, ct).ConfigureAwait(false);
            TestAssert.Equal(callers.Length, runs);
        }

        private static async Task FailureAsync(CancellationToken ct)
        {
            int runs = 0;
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                if (Interlocked.Increment(ref runs) == 1) throw new InvalidOperationException("First run fails.");
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(agent);
            endpoint.DeduplicateMessages = true;
            await TestAssert.ThrowsAsync<InvalidOperationException>(() => endpoint.SendMessageAsync(Request("m"), token: ct), "The first run fails.").ConfigureAwait(false);
            TestAssert.Equal(TaskState.Completed, (await endpoint.SendMessageAsync(Request("m"), token: ct).ConfigureAwait(false)).Task!.Status.State);
            TestAssert.Equal(2, runs);
        }

        private static async Task MessageAnswerAsync(CancellationToken ct)
        {
            int runs = 0;
            ScriptedAgent agent = new ScriptedAgent((context, queue, updater, token) =>
            {
                Interlocked.Increment(ref runs);
                return updater.ReturnMessageAsync(new Message { Role = Role.Agent, MessageId = "r", Parts = new List<Part> { Part.FromText("hi") } }, token).AsTask();
            });
            using A2AEndpoint endpoint = A2AHostFixture.EndpointOf(agent);
            endpoint.DeduplicateMessages = true;
            TestAssert.NotNull((await endpoint.SendMessageAsync(Request("m"), token: ct).ConfigureAwait(false)).Message, "The first answer is a message.");
            TestAssert.Equal(A2AErrorCode.InvalidParams, (await A2AHostSuites.ErrorAsync(() => endpoint.SendMessageAsync(Request("m"), token: ct)).ConfigureAwait(false)).ErrorCode);
            TestAssert.Equal(1, runs);
        }

        private static async Task AcrossEndpointsAsync(CancellationToken ct)
        {
            int runs = 0;
            InMemoryA2ATaskStore store = new InMemoryA2ATaskStore();
            using A2AEndpoint first = A2AHostFixture.EndpointOf(Counter(() => Interlocked.Increment(ref runs)), store);
            using A2AEndpoint second = A2AHostFixture.EndpointOf(Counter(() => Interlocked.Increment(ref runs)), store);
            first.DeduplicateMessages = second.DeduplicateMessages = true;
            string id = (await first.SendMessageAsync(Request("m"), token: ct).ConfigureAwait(false)).Task!.Id;
            TestAssert.Equal(id, (await second.SendMessageAsync(Request("m"), token: ct).ConfigureAwait(false)).Task!.Id);
            TestAssert.Equal(1, runs);
        }

        private static async Task ClaimLimitAsync(CancellationToken ct)
        {
            InMemoryA2ATaskStore store = new InMemoryA2ATaskStore { MaxMessageClaims = 2 };
            A2ACallContext context = new A2ACallContext();
            TestAssert.Null(await store.ClaimMessageAsync("a", "1", context, ct).ConfigureAwait(false), "Granted.");
            TestAssert.Equal("1", await store.ClaimMessageAsync("a", "2", context, ct).ConfigureAwait(false), "The owner is returned.");
            await store.ClaimMessageAsync("b", "2", context, ct).ConfigureAwait(false);
            await store.ClaimMessageAsync("c", "3", context, ct).ConfigureAwait(false);
            TestAssert.Null(await store.ClaimMessageAsync("a", "4", context, ct).ConfigureAwait(false), "The oldest claim is forgotten.");
            await store.ReleaseMessageAsync("a", "other", context, ct).ConfigureAwait(false);
            TestAssert.Equal("4", await store.ClaimMessageAsync("a", "5", context, ct).ConfigureAwait(false), "Only the owner releases.");
            await store.ReleaseMessageAsync("a", "4", context, ct).ConfigureAwait(false);
            TestAssert.Null(await store.ClaimMessageAsync("a", "5", context, ct).ConfigureAwait(false), "It can be claimed again.");
            TestAssert.Throws<ArgumentOutOfRangeException>(() => store.MaxMessageClaims = 0, "The limit is at least 1.");
        }

        private static ScriptedAgent Counter(Action count)
        {
            return new ScriptedAgent(async (context, queue, updater, token) =>
            {
                count();
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
        }

        private static SendMessageRequest Request(string messageId)
        {
            SendMessageRequest request = A2ABindingFixture.Request("go");
            request.Message.MessageId = messageId;
            return request;
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "a2a", "a2a-dedup" });
        }
    }
}
