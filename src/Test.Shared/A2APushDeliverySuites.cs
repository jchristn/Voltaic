namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;
    using Voltaic.A2A;

    /// <summary>
    /// Push notification delivery: the store, the delivery ID, signing, and the outcome of each attempt.
    /// </summary>
    public static class A2APushDeliverySuites
    {
        /// <summary>
        /// Cases.
        /// </summary>
        public static TestSuiteDescriptor Cases()
        {
            const string suiteId = "A2A.PushDelivery";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(suiteId, "HookSignsTheBody", "The hook sees the exact body and adds a signature the receiver can check; every attempt runs it again", HookAsync),
                Case(suiteId, "IdIsStable", "The delivery ID is the same for each attempt and different for each event", IdAsync),
                Case(suiteId, "AttemptsAreReported", "PushNotificationAttempted reports status, errors, and whether another attempt follows", AttemptsAsync),
                Case(suiteId, "HookFailure", "A hook that throws fails the attempt, sends nothing, and does not disturb the task", HookFailureAsync),
                Case(suiteId, "HookTimeout", "A hook that never returns ends with the attempt's timeout", HookTimeoutAsync),
                Case(suiteId, "StoreSurvivesRestart", "A new endpoint on the same stores delivers to a webhook registered before", RestartAsync),
                Case(suiteId, "OrderWithSlowStore", "Events arrive in order when the store takes a different time for each read", OrderAsync),
                Case(suiteId, "Shutdown", "Disposing the endpoint ends a delivery and reports it as canceled", ShutdownAsync),
                Case(suiteId, "FailingStore", "A push store that fails does not fail the task", FailingStoreAsync),
                Case(suiteId, "RefusedAddress", "A webhook whose host resolves to a private address is never contacted", RefusedAddressAsync)
            };
            return new TestSuiteDescriptor(suiteId, "A2A push notification delivery", cases);
        }

        private static async Task HookAsync(CancellationToken ct)
        {
            byte[] secret = RandomNumberGenerator.GetBytes(32);
            using WebhookReceiver receiver = new WebhookReceiver();
            receiver.EnqueueStatus(500);
            using A2AEndpoint endpoint = Endpoint();
            ConcurrentQueue<int> attempts = new ConcurrentQueue<int>();
            endpoint.PushNotificationRequestHook = (request, token) =>
            {
                attempts.Enqueue(request.Attempt);
                TestAssert.True(request.Url.Port == receiver.Port && request.Configuration.Id == "c1" && request.AgentId.Length == 0, "The hook knows the target.");
                request.Headers.TryAddWithoutValidation("X-Signature", Convert.ToHexString(HMACSHA256.HashData(secret, request.Body.Span)));
                return Task.CompletedTask;
            };
            await endpoint.SendMessageAsync(Request("go", receiver.Url), token: ct).ConfigureAwait(false);
            TestAssert.True(await receiver.WaitForAsync(2, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false), "The event is delivered again after the 500.");
            foreach (ReceivedWebhook received in receiver.Requests)
            {
                TestAssert.Equal(Convert.ToHexString(HMACSHA256.HashData(secret, System.Text.Encoding.UTF8.GetBytes(received.Body))), received.Headers["X-Signature"], "The signature fits the body.");
            }

            TestAssert.Equal("1,2", String.Join(",", attempts));
        }

        private static async Task IdAsync(CancellationToken ct)
        {
            using WebhookReceiver receiver = new WebhookReceiver();
            receiver.EnqueueStatus(503);
            using A2AEndpoint endpoint = Endpoint(new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            }));
            await endpoint.SendMessageAsync(Request("go", receiver.Url), token: ct).ConfigureAwait(false);
            TestAssert.True(await receiver.WaitForAsync(3, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false), "Two events, one of them twice.");
            string[] ids = receiver.Requests.Select(received => received.Headers[A2AProtocol.NotificationIdHeader]).ToArray();
            TestAssert.True(ids[0] == ids[1] && ids[1] != ids[2] && ids[0].Length > 0, String.Join(",", ids));
        }

        private static async Task AttemptsAsync(CancellationToken ct)
        {
            using WebhookReceiver receiver = new WebhookReceiver();
            receiver.EnqueueStatus(500, 204);
            using A2AEndpoint endpoint = Endpoint();
            ConcurrentQueue<A2APushNotificationAttemptedEventArgs> seen = new ConcurrentQueue<A2APushNotificationAttemptedEventArgs>();
            endpoint.PushNotificationAttempted += (sender, attempt) =>
            {
                seen.Enqueue(attempt);
                throw new InvalidOperationException("A failing handler changes nothing.");
            };
            string task = (await endpoint.SendMessageAsync(Request("go", receiver.Url), token: ct).ConfigureAwait(false)).Task!.Id;
            await A2AHostSuites.WaitAsync(() => Task.FromResult(seen.Count == 2), "Two attempts are reported.", ct).ConfigureAwait(false);
            A2APushNotificationAttemptedEventArgs[] attempts = seen.ToArray();
            TestAssert.True(!attempts[0].Succeeded && attempts[0].StatusCode == 500 && attempts[0].Error == "http_error" && attempts[0].WillRetry && attempts[0].Attempt == 1, "The first failed and is repeated.");
            TestAssert.True(attempts[1].Succeeded && attempts[1].StatusCode == 204 && attempts[1].Error == null && !attempts[1].WillRetry && attempts[1].Attempt == 2, "The second succeeded.");
            TestAssert.True(attempts.All(attempt => attempt.TaskId == task && attempt.ConfigurationId == "c1" && attempt.DeliveryId == attempts[0].DeliveryId && attempt.Duration > TimeSpan.Zero), "Both name the delivery.");
        }

        private static async Task HookFailureAsync(CancellationToken ct)
        {
            using WebhookReceiver receiver = new WebhookReceiver();
            using A2AEndpoint endpoint = Endpoint();
            endpoint.PushNotificationMaxAttempts = 1;
            endpoint.PushNotificationRequestHook = (request, token) => throw new InvalidOperationException("No key.");
            A2APushNotificationAttemptedEventArgs attempt = await SendAndWaitAsync(endpoint, receiver.Url, ct).ConfigureAwait(false);
            TestAssert.True(!attempt.Succeeded && attempt.Error == "hook" && attempt.StatusCode == null && !attempt.WillRetry, "The failure is the hook's: " + attempt.Error);
            TestAssert.Equal(0, receiver.Requests.Count, "Nothing unsigned is sent.");
        }

        private static async Task HookTimeoutAsync(CancellationToken ct)
        {
            using WebhookReceiver receiver = new WebhookReceiver();
            using A2AEndpoint endpoint = Endpoint();
            endpoint.PushNotificationMaxAttempts = 1;
            endpoint.PushNotificationTimeoutMs = 1000;
            endpoint.PushNotificationRequestHook = (request, token) => Task.Delay(Timeout.Infinite, CancellationToken.None);
            TestAssert.Equal("hook", (await SendAndWaitAsync(endpoint, receiver.Url, ct).ConfigureAwait(false)).Error);
            TestAssert.Equal(0, receiver.Requests.Count);
        }

        private static async Task RestartAsync(CancellationToken ct)
        {
            using WebhookReceiver receiver = new WebhookReceiver();
            InMemoryA2ATaskStore tasks = new InMemoryA2ATaskStore();
            InMemoryA2APushConfigStore configs = new InMemoryA2APushConfigStore();
            string id;
            using (A2AEndpoint first = Endpoint(tasks: tasks, configs: configs))
            {
                id = (await first.SendMessageAsync(Request("ask", receiver.Url), token: ct).ConfigureAwait(false)).Task!.Id;
                TestAssert.True(await receiver.WaitForAsync(2, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false), "The first endpoint delivers.");
            }

            using A2AEndpoint second = Endpoint(tasks: tasks, configs: configs);
            int before = receiver.Requests.Count;
            await second.CancelTaskAsync(new CancelTaskRequest { Id = id }, token: ct).ConfigureAwait(false);
            TestAssert.True(await receiver.WaitForAsync(before + 1, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false), "The second endpoint delivers too.");
            TestAssert.True(receiver.Requests.Last().Body.Contains("TASK_STATE_CANCELED", StringComparison.Ordinal), receiver.Requests.Last().Body);
        }

        private static async Task OrderAsync(CancellationToken ct)
        {
            using WebhookReceiver receiver = new WebhookReceiver();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                for (int i = 0; i < 10; i++)
                {
                    await updater.AddArtifactAsync(new Artifact { ArtifactId = "a" + i, Parts = new List<Part> { Part.FromText("x") } }, token: token).ConfigureAwait(false);
                }

                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            using A2AEndpoint endpoint = Endpoint(agent, configs: new UnevenPushStore());
            await endpoint.SendMessageAsync(Request("go", receiver.Url), token: ct).ConfigureAwait(false);
            TestAssert.True(await receiver.WaitForAsync(11, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false), "Every event is delivered.");
            string[] bodies = receiver.Requests.Select(received => received.Body).ToArray();
            for (int i = 0; i < 10; i++) TestAssert.True(bodies[i].Contains($"\"a{i}\"", StringComparison.Ordinal), $"Event {i} is in place: {bodies[i]}");
            TestAssert.True(bodies[10].Contains("TASK_STATE_COMPLETED", StringComparison.Ordinal), bodies[10]);
        }

        private static async Task ShutdownAsync(CancellationToken ct)
        {
            A2AEndpoint endpoint = Endpoint();
            TaskCompletionSource<bool> hooked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<A2APushNotificationAttemptedEventArgs> attempted = new TaskCompletionSource<A2APushNotificationAttemptedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            endpoint.PushNotificationAttempted += (sender, attempt) => attempted.TrySetResult(attempt);
            endpoint.PushNotificationRequestHook = async (request, token) =>
            {
                hooked.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            };
            await endpoint.SendMessageAsync(Request("go", "http://127.0.0.1:9/hook"), token: ct).ConfigureAwait(false);
            await hooked.Task.WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            endpoint.Dispose();
            A2APushNotificationAttemptedEventArgs last = await attempted.Task.WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            TestAssert.True(!last.Succeeded && !last.WillRetry && last.Error == "canceled", "The attempt was canceled: " + last.Error);
        }

        private static async Task FailingStoreAsync(CancellationToken ct)
        {
            FailingPushStore store = new FailingPushStore();
            using A2AEndpoint endpoint = Endpoint(configs: store);
            ConcurrentQueue<string> log = new ConcurrentQueue<string>();
            endpoint.Log += (sender, message) => log.Enqueue(message);
            TestAssert.Equal(TaskState.Completed, (await endpoint.SendMessageAsync(A2ABindingFixture.Request("go"), token: ct).ConfigureAwait(false)).Task!.Status.State);
            TestAssert.True(log.Any(line => line.Contains("push", StringComparison.OrdinalIgnoreCase)), "The failure is logged.");
        }

        private static async Task RefusedAddressAsync(CancellationToken ct)
        {
            using WebhookReceiver receiver = new WebhookReceiver();
            using A2AEndpoint endpoint = Endpoint();
            OutboundResolver.Use(endpoint.PushNotificationAddressPolicy = new Voltaic.Core.OutboundAddressPolicy(), System.Net.IPAddress.Loopback);
            endpoint.PushNotificationMaxAttempts = 1;
            A2APushNotificationAttemptedEventArgs attempt = await SendAndWaitAsync(endpoint, $"http://hooks.example.com:{receiver.Port}/hook", ct).ConfigureAwait(false);
            TestAssert.Equal("address_refused", attempt.Error);
            TestAssert.Equal(0, receiver.Requests.Count);
        }

        private static async Task<A2APushNotificationAttemptedEventArgs> SendAndWaitAsync(A2AEndpoint endpoint, string url, CancellationToken ct)
        {
            TaskCompletionSource<A2APushNotificationAttemptedEventArgs> attempted = new TaskCompletionSource<A2APushNotificationAttemptedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            endpoint.PushNotificationAttempted += (sender, attempt) => attempted.TrySetResult(attempt);
            TestAssert.Equal(TaskState.Completed, (await endpoint.SendMessageAsync(Request("go", url), token: ct).ConfigureAwait(false)).Task!.Status.State, "The task completes.");
            return await attempted.Task.WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        }

        private static A2AEndpoint Endpoint(IA2AAgentHandler? handler = null, IA2ATaskStore? tasks = null, IA2APushConfigStore? configs = null)
        {
            ScriptedAgent once = new ScriptedAgent(async (context, queue, updater, token) => await updater.CompleteAsync(token: token).ConfigureAwait(false));
            A2AAgent agent = new A2AAgent(String.Empty, A2ABindingFixture.CreateCard("https://agent.example.com"), handler ?? (tasks != null ? A2AHostSuites.Worker() : once), tasks);
            if (configs != null) agent.PushConfigStore = configs;
            return new A2AEndpoint(agent) { PushNotificationAddressPolicy = new Voltaic.Core.OutboundAddressPolicy().Allow("127.0.0.1").Allow("::1") };
        }

        private static SendMessageRequest Request(string text, string url)
        {
            SendMessageRequest request = A2ABindingFixture.Request(text);
            request.Configuration = new SendMessageConfiguration { PushNotificationConfig = new PushNotificationConfig { Id = "c1", Url = url } };
            return request;
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "a2a", "a2a-push" });
        }
    }
}
