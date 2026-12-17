namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;
    using Voltaic.A2A;

    /// <summary>
    /// A2A streams: they end when the task does, every subscriber gets the same events, a terminal state never changes,
    /// and HTTP+JSON answers an early failure with an error status.
    /// </summary>
    public static class A2AStreamSuites
    {
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(8);
        private static readonly TaskState[] _TerminalStates = { TaskState.Completed, TaskState.Failed, TaskState.Canceled, TaskState.Rejected };

        /// <summary>
        /// Cases.
        /// </summary>
        public static TestSuiteDescriptor Cases()
        {
            const string suiteId = "A2A.Streams";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (string binding in A2ABindingFixture.Bindings)
            {
                cases.Add(Case(suiteId, $"SubscriptionEndsWithTask-{binding}", $"A subscription yields the event with the terminal state and then ends, for every terminal state, over {binding}", ct => SubscriptionEndsAsync(binding, ct)));
                cases.Add(Case(suiteId, $"SubscribersGetTheSameEvents-{binding}", $"Two subscribers of one task get the same events in the same order, an interrupted state does not end them, and both end with the task, over {binding}", ct => TwoSubscribersAsync(binding, ct)));
                cases.Add(Case(suiteId, $"SendStreamEndsWithTask-{binding}", $"A streaming send ends at the terminal state even when another caller cancels the task or the handler keeps running, over {binding}", ct => SendStreamEndsAsync(binding, ct)));
                cases.Add(Case(suiteId, $"TerminalStateIsFinal-{binding}", $"Events a handler writes after a cancel neither change the task nor bring it back, over {binding}", ct => TerminalIsFinalAsync(binding, ct)));
                cases.Add(Case(suiteId, $"EarlyErrorsAreTyped-{binding}", $"Subscribing to an unknown or finished task fails at once with the A2A error, over {binding}", ct => EarlyErrorsAsync(binding, ct)));
                cases.Add(Case(suiteId, $"StreamingCapabilityIsEnforced-{binding}", $"A card that declares streaming false refuses streaming operations with UnsupportedOperation; a card that does not declare it keeps streaming, over {binding}", ct => CapabilityAsync(binding, ct)));
            }

            cases.Add(Case(suiteId, "RestSubscribeStatuses", "HTTP+JSON answers GET and POST subscribe of an unknown task with 404 and the usual error body, and serves both methods for a known one", RestStatusesAsync));
            cases.Add(Case(suiteId, "RestFailureMidStreamClosesConnection", "When a handler fails after the stream has started, HTTP+JSON closes the connection instead of leaving the client waiting", RestMidStreamFailureAsync));
            cases.Add(Case(suiteId, "RestSlowFirstEventStillStarts", "A streaming send whose agent is silent for a while sends its headers without waiting for the first event", RestSlowFirstEventAsync));
            foreach (string binding in A2ABindingFixture.Bindings)
            {
                cases.Add(Case(suiteId, $"BackgroundSendFinishes-{binding}", $"A returnImmediately send keeps running after the call returns, and stopping the server cancels it, over {binding}", ct => BackgroundAsync(binding, ct)));
                cases.Add(Case(suiteId, $"DisconnectKeepsTaskRunning-{binding}", $"When a streaming client disconnects, the handler keeps running, its events are saved, and the client can subscribe again, over {binding}", ct => DisconnectAsync(binding, ct)));
                cases.Add(Case(suiteId, $"HandlerFailureEndsTask-{binding}", $"A handler that throws during a streaming send leaves the task failed and ends other subscriptions, without exposing the error, over {binding}", ct => FailureEndsTaskAsync(binding, ct)));
                cases.Add(Case(suiteId, $"HandlerOutlivesStream-{binding}", $"A handler that cleans up after completing its task is not cancelled when the stream ends, and its late failure is logged, over {binding}", ct => HandlerOutlivesStreamAsync(binding, ct)));
            }

            cases.Add(Case(suiteId, "SubscribeRacesLastEvent", "An event written while a subscriber joins is never lost or delivered twice, and the subscription always ends", SubscribeRaceAsync));
            cases.Add(Case(suiteId, "CancelRacesHandler", "A cancel racing a running handler leaves one terminal state, and every event before it is kept", CancelRaceAsync));
            cases.Add(Case(suiteId, "SlowStoreKeepsOrder", "With a slow task store, events are still applied and delivered in order", SlowStoreAsync));
            cases.Add(Case(suiteId, "GatesAreReleased", "Nothing is kept per task once it has no writer and no subscriber", GatesReleasedAsync));
            return new TestSuiteDescriptor(suiteId, "A2A stream lifetime and event order", cases);
        }

        private static async Task SubscriptionEndsAsync(string binding, CancellationToken ct)
        {
            foreach (TaskState state in _TerminalStates)
            {
                foreach (bool wholeTask in new[] { false, true })
                {
                    TaskCompletionSource<bool> finish = NewSignal();
                    ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
                    {
                        await updater.StartAsync(token: token).ConfigureAwait(false);
                        await finish.Task.WaitAsync(token).ConfigureAwait(false);
                        if (wholeTask)
                        {
                            await queue.WriteAsync(new StreamResponse
                            {
                                Task = new AgentTask { Id = context.TaskId, ContextId = context.ContextId, Status = new Voltaic.A2A.TaskStatus { State = state } }
                            }, token).ConfigureAwait(false);
                        }
                        else
                        {
                            await updater.UpdateStatusAsync(state, token: token).ConfigureAwait(false);
                        }
                    });
                    await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, agent, ct).ConfigureAwait(false);
                    string id = await StartTaskAsync(fixture, ct).ConfigureAwait(false);
                    Collector subscriber = new Collector(fixture.SubscribeAsync, id, ct);
                    await subscriber.WaitForAsync(1).ConfigureAwait(false);
                    finish.TrySetResult(true);
                    await subscriber.WaitForEndAsync().ConfigureAwait(false);

                    StreamResponse last = subscriber.Events.Last();
                    TaskState? reported = wholeTask ? last.Task?.Status.State : last.StatusUpdate?.Status.State;
                    TestAssert.Equal(state, reported ?? TaskState.Unspecified, $"The last event carries {state} (whole task: {wholeTask}).");
                }
            }
        }

        private static async Task TwoSubscribersAsync(string binding, CancellationToken ct)
        {
            TaskCompletionSource<bool> proceed = NewSignal();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await proceed.Task.WaitAsync(token).ConfigureAwait(false);
                await updater.UpdateStatusAsync(TaskState.InputRequired, token: token).ConfigureAwait(false);
                await updater.UpdateStatusAsync(TaskState.AuthRequired, token: token).ConfigureAwait(false);
                for (int i = 0; i < 20; i++)
                {
                    await updater.AddArtifactAsync(new Artifact { ArtifactId = "a" + i, Parts = new List<Part> { Part.FromText("x") } }, token: token).ConfigureAwait(false);
                }

                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, agent, ct).ConfigureAwait(false);
            string id = await StartTaskAsync(fixture, ct).ConfigureAwait(false);
            await WaitForStateAsync(fixture, id, TaskState.Working, ct).ConfigureAwait(false);
            Collector first = new Collector(fixture.SubscribeAsync, id, ct);
            Collector second = new Collector(fixture.SubscribeAsync, id, ct);
            await first.WaitForAsync(1).ConfigureAwait(false);
            await second.WaitForAsync(1).ConfigureAwait(false);
            proceed.TrySetResult(true);
            await first.WaitForEndAsync().ConfigureAwait(false);
            await second.WaitForEndAsync().ConfigureAwait(false);

            string expected = "task:Working,InputRequired,AuthRequired," + String.Join(",", Enumerable.Range(0, 20).Select(i => "a" + i)) + ",Completed";
            TestAssert.Equal(expected, Describe(first.Events), "First subscriber: " + Describe(first.Events));
            TestAssert.Equal(expected, Describe(second.Events), "Second subscriber: " + Describe(second.Events));
        }

        private static async Task SendStreamEndsAsync(string binding, CancellationToken ct)
        {
            // Another caller cancels while the handler ignores its token.
            TaskCompletionSource<bool> release = NewSignal();
            ScriptedAgent stubborn = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await release.Task.ConfigureAwait(false);
            });
            await using (A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, stubborn, ct).ConfigureAwait(false))
            {
                Collector sender = new Collector((id, token) => fixture.StreamAsync(A2ABindingFixture.Request("go"), token), String.Empty, ct);
                await sender.WaitForAsync(1).ConfigureAwait(false);
                string id = sender.Events[0].StatusUpdate!.TaskId;
                Collector subscriber = new Collector(fixture.SubscribeAsync, id, ct);
                await subscriber.WaitForAsync(1).ConfigureAwait(false);
                AgentTask canceled = await fixture.CancelAsync(id, ct).ConfigureAwait(false);
                TestAssert.Equal(TaskState.Canceled, canceled.Status.State);
                await sender.WaitForEndAsync().ConfigureAwait(false);
                await subscriber.WaitForEndAsync().ConfigureAwait(false);
                TestAssert.Equal("Working,Canceled", Describe(sender.Events), "The sender sees the cancel: " + Describe(sender.Events));
                TestAssert.Equal("task:Working,Canceled", Describe(subscriber.Events), "The subscriber sees the cancel: " + Describe(subscriber.Events));
                release.TrySetResult(true);
            }

            // The handler keeps running after it completed the task.
            TaskCompletionSource<bool> cleanup = NewSignal();
            ScriptedAgent lingering = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
                await cleanup.Task.ConfigureAwait(false);
            });
            await using (A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, lingering, ct).ConfigureAwait(false))
            {
                Collector sender = new Collector((id, token) => fixture.StreamAsync(A2ABindingFixture.Request("go"), token), String.Empty, ct);
                await sender.WaitForEndAsync().ConfigureAwait(false);
                TestAssert.Equal("Completed", Describe(sender.Events));
                cleanup.TrySetResult(true);
            }
        }

        private static async Task BackgroundAsync(string binding, CancellationToken ct)
        {
            TaskCompletionSource<bool> stopped = NewSignal();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                if (context.Message.Parts[0].Text == "hang")
                {
                    token.Register(() => stopped.TrySetResult(true));
                    await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                }

                await Task.Delay(300, token).ConfigureAwait(false);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, agent, ct).ConfigureAwait(false);
            string id = await StartTaskAsync(fixture, ct).ConfigureAwait(false);
            await WaitForStateAsync(fixture, id, TaskState.Completed, ct).ConfigureAwait(false);

            SendMessageResponse hanging = await fixture.SendAsync(A2ABindingFixture.Request("hang", returnImmediately: true), ct).ConfigureAwait(false);
            await WaitForStateAsync(fixture, hanging.Task!.Id, TaskState.Working, ct).ConfigureAwait(false);
            TestAssert.False(stopped.Task.IsCompleted, "The handler is still running.");
            fixture.HttpServer?.Stop();
            fixture.GrpcServer?.Stop();
            await stopped.Task.WaitAsync(_Wait, ct).ConfigureAwait(false);
        }

        private static async Task DisconnectAsync(string binding, CancellationToken ct)
        {
            TaskCompletionSource<bool> go = NewSignal();
            TaskCompletionSource<bool> finish = NewSignal();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await go.Task.WaitAsync(token).ConfigureAwait(false);
                for (int i = 0; i < 20; i++)
                {
                    await updater.AddArtifactAsync(new Artifact { ArtifactId = "a" + i, Parts = new List<Part> { Part.FromText("x") } }, token: token).ConfigureAwait(false);
                    await Task.Delay(5, token).ConfigureAwait(false);
                }

                await finish.Task.WaitAsync(token).ConfigureAwait(false);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, agent, ct).ConfigureAwait(false);
            string id = String.Empty;
            using (CancellationTokenSource disconnect = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                await foreach (StreamResponse item in fixture.StreamAsync(A2ABindingFixture.Request("go"), disconnect.Token).ConfigureAwait(false))
                {
                    id = item.StatusUpdate!.TaskId;
                    break;
                }

                disconnect.Cancel();
            }

            await Task.Delay(100, ct).ConfigureAwait(false);
            go.TrySetResult(true);
            Collector again = new Collector(fixture.SubscribeAsync, id, ct);
            await again.WaitForAsync(1).ConfigureAwait(false);
            finish.TrySetResult(true);
            await again.WaitForEndAsync().ConfigureAwait(false);
            AgentTask task = await fixture.GetAsync(id, ct).ConfigureAwait(false);
            TestAssert.Equal(TaskState.Completed, task.Status.State);
            TestAssert.Equal(String.Join(",", Enumerable.Range(0, 20).Select(i => "a" + i)), String.Join(",", task.Artifacts!.Select(artifact => artifact.ArtifactId)), "Every event after the disconnect is saved.");
        }

        private static async Task FailureEndsTaskAsync(string binding, CancellationToken ct)
        {
            TaskCompletionSource<bool> fail = NewSignal();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await fail.Task.WaitAsync(token).ConfigureAwait(false);
                throw new InvalidOperationException("secret detail");
            });
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, agent, ct).ConfigureAwait(false);
            Collector sender = new Collector((id, token) => fixture.StreamAsync(A2ABindingFixture.Request("go"), token), String.Empty, ct);
            await sender.WaitForAsync(1).ConfigureAwait(false);
            string taskId = sender.Events[0].StatusUpdate!.TaskId;
            Collector other = new Collector(fixture.SubscribeAsync, taskId, ct);
            await other.WaitForAsync(1).ConfigureAwait(false);
            fail.TrySetResult(true);
            await other.WaitForEndAsync().ConfigureAwait(false);
            TestAssert.Equal("task:Working,Failed", Describe(other.Events));
            AgentTask task = await fixture.GetAsync(taskId, ct).ConfigureAwait(false);
            TestAssert.Equal(TaskState.Failed, task.Status.State);
            TestAssert.False(System.Text.Json.JsonSerializer.Serialize(task, A2AJson.DefaultOptions).Contains("secret", StringComparison.Ordinal), "The detail is not stored.");
            try
            {
                await sender.WaitForEndAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is TimeoutException))
            {
                TestAssert.False(ex.Message.Contains("secret", StringComparison.Ordinal), "The detail is not sent: " + ex.Message);
            }

            TestAssert.Equal("Working", Describe(sender.Events), "The sender gets the error, as before, and no made-up event.");
        }

        private static async Task HandlerOutlivesStreamAsync(string binding, CancellationToken ct)
        {
            TaskCompletionSource<bool> cleaned = NewSignal();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
                try
                {
                    await Task.Delay(300, token).ConfigureAwait(false);
                    cleaned.TrySetResult(true);
                }
                catch (OperationCanceledException)
                {
                    cleaned.TrySetResult(false);
                }

                throw new InvalidOperationException("late failure");
            });
            TaskCompletionSource<bool> logged = NewSignal();
            EventHandler<string> log = (sender, message) =>
            {
                if (message.Contains("late failure", StringComparison.Ordinal)) logged.TrySetResult(true);
            };
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, agent, ct, http: s => s.Log += log, grpc: s => s.Log += log).ConfigureAwait(false);
            Collector sender = new Collector((id, token) => fixture.StreamAsync(A2ABindingFixture.Request("go"), token), String.Empty, ct);
            await sender.WaitForEndAsync().ConfigureAwait(false);
            TestAssert.Equal("Completed", Describe(sender.Events));
            TestAssert.True(await cleaned.Task.WaitAsync(_Wait, ct).ConfigureAwait(false), "The cleanup was not interrupted.");
            await logged.Task.WaitAsync(_Wait, ct).ConfigureAwait(false);
        }

        private static async Task TerminalIsFinalAsync(string binding, CancellationToken ct)
        {
            TaskCompletionSource<bool> canceled = NewSignal();
            TaskCompletionSource<bool> wrote = NewSignal();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await canceled.Task.ConfigureAwait(false);
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await updater.AddArtifactAsync(new Artifact { ArtifactId = "late", Parts = new List<Part> { Part.FromText("late") } }, token: token).ConfigureAwait(false);
                await queue.WriteAsync(new StreamResponse { Task = new AgentTask { Id = context.TaskId, ContextId = context.ContextId, Status = new Voltaic.A2A.TaskStatus { State = TaskState.Working } } }, token).ConfigureAwait(false);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
                wrote.TrySetResult(true);
            });
            List<string> logs = new List<string>();
            EventHandler<string> log = (sender, message) => { lock (logs) logs.Add(message); };
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, agent, ct, http: s => s.Log += log, grpc: s => s.Log += log).ConfigureAwait(false);
            string id = await StartTaskAsync(fixture, ct).ConfigureAwait(false);
            await WaitForStateAsync(fixture, id, TaskState.Working, ct).ConfigureAwait(false);
            TestAssert.Equal(TaskState.Canceled, (await fixture.CancelAsync(id, ct).ConfigureAwait(false)).Status.State);
            canceled.TrySetResult(true);
            await wrote.Task.WaitAsync(_Wait, ct).ConfigureAwait(false);
            await Task.Delay(150, ct).ConfigureAwait(false);
            AgentTask after = await fixture.GetAsync(id, ct).ConfigureAwait(false);
            TestAssert.Equal(TaskState.Canceled, after.Status.State, $"A canceled task stays canceled, got {after.Status.State}.");
            TestAssert.False(after.Artifacts != null && after.Artifacts.Any(artifact => artifact.ArtifactId == "late"), "A late artifact is ignored.");
            lock (logs) TestAssert.True(logs.Any(line => line.Contains("Ignored", StringComparison.Ordinal) && line.Contains(id, StringComparison.Ordinal)), "Ignored events are logged: " + String.Join(" | ", logs));
        }

        private static async Task EarlyErrorsAsync(string binding, CancellationToken ct)
        {
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) => await updater.CompleteAsync(token: token).ConfigureAwait(false));
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, agent, ct).ConfigureAwait(false);
            Stopwatch watch = Stopwatch.StartNew();
            A2AProtocolException missing = await FailureAsync(fixture.SubscribeAsync("no-such-task", ct)).ConfigureAwait(false);
            TestAssert.Equal(A2AErrorCode.TaskNotFound, missing.ErrorCode, $"Unknown task: {missing.ErrorCode}");

            SendMessageResponse done = await fixture.SendAsync(A2ABindingFixture.Request("go"), ct).ConfigureAwait(false);
            A2AProtocolException finished = await FailureAsync(fixture.SubscribeAsync(done.Task!.Id, ct)).ConfigureAwait(false);
            TestAssert.Equal(A2AErrorCode.UnsupportedOperation, finished.ErrorCode, $"Finished task: {finished.ErrorCode}");
            A2AProtocolException send = await FailureAsync(fixture.StreamAsync(A2ABindingFixture.Request("go", "no-such-task"), ct)).ConfigureAwait(false);
            TestAssert.Equal(A2AErrorCode.TaskNotFound, send.ErrorCode, $"Streaming to an unknown task: {send.ErrorCode}");
            TestAssert.True(watch.Elapsed < _Wait, "Errors arrive at once.");
        }

        private static async Task CapabilityAsync(string binding, CancellationToken ct)
        {
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) => await updater.CompleteAsync(token: token).ConfigureAwait(false));
            await using (A2ABindingFixture refused = await A2ABindingFixture.StartAsync(binding, agent, ct, card => card.Capabilities.Streaming = false).ConfigureAwait(false))
            {
                A2AProtocolException send = await FailureAsync(refused.StreamAsync(A2ABindingFixture.Request("go"), ct)).ConfigureAwait(false);
                TestAssert.Equal(A2AErrorCode.UnsupportedOperation, send.ErrorCode);
                A2AProtocolException subscribe = await FailureAsync(refused.SubscribeAsync("any", ct)).ConfigureAwait(false);
                TestAssert.Equal(A2AErrorCode.UnsupportedOperation, subscribe.ErrorCode);
                SendMessageResponse sent = await refused.SendAsync(A2ABindingFixture.Request("go"), ct).ConfigureAwait(false);
                TestAssert.Equal(TaskState.Completed, sent.Task!.Status.State, "Operations that do not stream still work.");
            }

            await using A2ABindingFixture undeclared = await A2ABindingFixture.StartAsync(binding, agent, ct, card => card.Capabilities.Streaming = null).ConfigureAwait(false);
            Collector stream = new Collector((id, token) => undeclared.StreamAsync(A2ABindingFixture.Request("go"), token), String.Empty, ct);
            await stream.WaitForEndAsync().ConfigureAwait(false);
            TestAssert.Equal("Completed", Describe(stream.Events));
        }

        private static async Task RestStatusesAsync(CancellationToken ct)
        {
            TaskCompletionSource<bool> finish = NewSignal();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await finish.Task.WaitAsync(token).ConfigureAwait(false);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync("http+json", agent, ct).ConfigureAwait(false);
            foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Post })
            {
                using HttpRequestMessage request = new HttpRequestMessage(method, fixture.BaseUrl + "/tasks/nope:subscribe");
                using HttpResponseMessage response = await fixture.Http.SendAsync(request, ct).WaitAsync(_Wait, ct).ConfigureAwait(false);
                TestAssert.Equal(HttpStatusCode.NotFound, response.StatusCode, $"{method} answers {(int)response.StatusCode}.");
                TestAssert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
                JsonProbe error = TestJson.ParseRoot(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Get("error");
                TestAssert.Equal(404, error.Get("code").Int());
                TestAssert.Equal("TASK_NOT_FOUND", error.Get("details")[0].Get("reason").String());
            }

            string id = await StartTaskAsync(fixture, ct).ConfigureAwait(false);
            List<Task<string>> bodies = new List<Task<string>>();
            foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Post })
            {
                HttpResponseMessage response = await fixture.Http.SendAsync(new HttpRequestMessage(method, $"{fixture.BaseUrl}/tasks/{id}:subscribe"), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                TestAssert.Equal(HttpStatusCode.OK, response.StatusCode);
                TestAssert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
                bodies.Add(response.Content.ReadAsStringAsync(ct));
            }

            finish.TrySetResult(true);
            foreach (string body in await Task.WhenAll(bodies).WaitAsync(_Wait, ct).ConfigureAwait(false))
            {
                TestAssert.True(body.Contains("TASK_STATE_COMPLETED", StringComparison.Ordinal), "Both methods stream to the end: " + body);
            }
        }

        private static async Task RestMidStreamFailureAsync(CancellationToken ct)
        {
            // The agent fails once the first event has arrived: Windows drops what is still unsent when a connection is aborted.
            TaskCompletionSource<bool> arrived = NewSignal();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await arrived.Task.WaitAsync(token).ConfigureAwait(false);
                throw new InvalidOperationException("secret detail");
            });
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync("http+json", agent, ct).ConfigureAwait(false);
            string received = String.Empty;
            using HttpResponseMessage response = await PostStreamAsync(fixture, ct).ConfigureAwait(false);
            try
            {
                using System.IO.Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                byte[] buffer = new byte[4096];
                using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(_Wait);
                while (true)
                {
                    int read = await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    received += Encoding.UTF8.GetString(buffer, 0, read);
                    if (received.Contains("WORKING", StringComparison.Ordinal)) arrived.TrySetResult(true);
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is HttpRequestException)
            {
                // Windows resets the connection; elsewhere HttpListener ends the body first. Either way the stream is over.
            }

            TestAssert.True(received.Contains("WORKING", StringComparison.Ordinal), "The events before the failure arrive: " + received);
            TestAssert.False(received.Contains("COMPLETED", StringComparison.Ordinal), "No terminal event is made up, which tells the client the stream was cut short.");
            TestAssert.False(received.Contains("secret", StringComparison.Ordinal), "Details are not sent.");
        }

        private static async Task RestSlowFirstEventAsync(CancellationToken ct)
        {
            TaskCompletionSource<bool> speak = NewSignal();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await speak.Task.WaitAsync(token).ConfigureAwait(false);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync("http+json", agent, ct).ConfigureAwait(false);
            using HttpResponseMessage response = await PostStreamAsync(fixture, ct).WaitAsync(_Wait, ct).ConfigureAwait(false);
            TestAssert.Equal(HttpStatusCode.OK, response.StatusCode, "Headers arrive while the agent is still silent.");
            speak.TrySetResult(true);
            string body = await response.Content.ReadAsStringAsync(ct).WaitAsync(_Wait, ct).ConfigureAwait(false);
            TestAssert.True(body.Contains("TASK_STATE_COMPLETED", StringComparison.Ordinal), "The stream then runs to its end.");
        }

        private static async Task SubscribeRaceAsync(CancellationToken ct)
        {
            for (int round = 0; round < 300; round++)
            {
                TaskCompletionSource<bool> go = NewSignal();
                ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
                {
                    await updater.StartAsync(token: token).ConfigureAwait(false);
                    await go.Task.WaitAsync(token).ConfigureAwait(false);
                    for (int i = 0; i < 3; i++) await updater.AddArtifactAsync(new Artifact { ArtifactId = "a" + i, Parts = new List<Part> { Part.FromText("x") } }, token: token).ConfigureAwait(false);
                    await updater.CompleteAsync(token: token).ConfigureAwait(false);
                });
                using A2AHttpServer server = new A2AHttpServer("localhost", TestPorts.GetFreePort(), A2ABindingFixture.CreateCard("http://localhost"), agent);
                SendMessageResponse accepted = await server.SendMessageAsync(A2ABindingFixture.Request("go", returnImmediately: true), false, ct).ConfigureAwait(false);
                string id = accepted.Task!.Id;
                Task release = Task.Run(() => go.TrySetResult(true), ct);
                Collector subscriber = new Collector((taskId, token) => server.SubscribeToTaskAsync(new SubscribeToTaskRequest { Id = taskId }, token), id, ct);
                try
                {
                    await subscriber.WaitForEndAsync().ConfigureAwait(false);
                }
                catch (A2AProtocolException ex) when (ex.ErrorCode == A2AErrorCode.UnsupportedOperation)
                {
                    // The task finished before the subscription began.
                    continue;
                }

                await release.ConfigureAwait(false);
                List<string> artifacts = new List<string>();
                foreach (StreamResponse item in subscriber.Events)
                {
                    if (item.Task?.Artifacts != null) artifacts.AddRange(item.Task.Artifacts.Select(artifact => artifact.ArtifactId));
                    if (item.ArtifactUpdate != null) artifacts.Add(item.ArtifactUpdate.Artifact.ArtifactId);
                }

                TestAssert.Equal("a0,a1,a2", String.Join(",", artifacts), $"Round {round}: the snapshot plus the later events have each artifact once: {String.Join(",", artifacts)}");
                TestAssert.Equal(TaskState.Completed, subscriber.Events.Last().StatusUpdate?.Status.State ?? TaskState.Unspecified, $"Round {round} ends with the terminal event.");
            }
        }

        private static async Task CancelRaceAsync(CancellationToken ct)
        {
            for (int round = 0; round < 200; round++)
            {
                TaskCompletionSource<bool> go = NewSignal();
                TaskCompletionSource<bool> done = NewSignal();
                ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
                {
                    await updater.StartAsync(token: token).ConfigureAwait(false);
                    await go.Task.WaitAsync(token).ConfigureAwait(false);
                    for (int i = 0; i < 10; i++) await updater.AddArtifactAsync(new Artifact { ArtifactId = "a" + i, Parts = new List<Part> { Part.FromText("x") } }, token: token).ConfigureAwait(false);
                    await updater.CompleteAsync(token: token).ConfigureAwait(false);
                    done.TrySetResult(true);
                });
                using A2AHttpServer server = new A2AHttpServer("localhost", TestPorts.GetFreePort(), A2ABindingFixture.CreateCard("http://localhost"), agent);
                string id = (await server.SendMessageAsync(A2ABindingFixture.Request("go", returnImmediately: true), false, ct).ConfigureAwait(false)).Task!.Id;
                Collector subscriber = new Collector((taskId, token) => server.SubscribeToTaskAsync(new SubscribeToTaskRequest { Id = taskId }, token), id, ct);
                await subscriber.WaitForAsync(1).ConfigureAwait(false);
                go.TrySetResult(true);
                try
                {
                    await server.CancelTaskAsync(new CancelTaskRequest { Id = id }, ct).ConfigureAwait(false);
                }
                catch (A2AProtocolException ex) when (ex.ErrorCode == A2AErrorCode.TaskNotCancelable)
                {
                }

                await subscriber.WaitForEndAsync().ConfigureAwait(false);
                await done.Task.WaitAsync(_Wait, ct).ConfigureAwait(false);
                TaskState final = subscriber.Events.Last().StatusUpdate!.Status.State;
                int delivered = subscriber.Events.Count(item => item.ArtifactUpdate != null);
                await Task.Delay(1, ct).ConfigureAwait(false);
                AgentTask stored = await server.GetTaskAsync(new GetTaskRequest { Id = id }, ct).ConfigureAwait(false);
                TestAssert.Equal(final, stored.Status.State, $"Round {round}: the stored state is the one subscribers saw last.");
                int snapshot = subscriber.Events[0].Task?.Artifacts?.Count ?? 0;
                TestAssert.Equal(snapshot + delivered, stored.Artifacts?.Count ?? 0, $"Round {round}: no accepted artifact is lost and none arrives after the end.");
            }
        }

        private static async Task SlowStoreAsync(CancellationToken ct)
        {
            TaskCompletionSource<bool> go = NewSignal();
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                await go.Task.WaitAsync(token).ConfigureAwait(false);
                for (int i = 0; i < 10; i++) await updater.AddArtifactAsync(new Artifact { ArtifactId = "a" + i, Parts = new List<Part> { Part.FromText("x") } }, token: token).ConfigureAwait(false);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            SlowTaskStore store = new SlowTaskStore(5);
            using A2AHttpServer server = new A2AHttpServer("localhost", TestPorts.GetFreePort(), A2ABindingFixture.CreateCard("http://localhost"), agent, store);
            string id = (await server.SendMessageAsync(A2ABindingFixture.Request("go", returnImmediately: true), false, ct).ConfigureAwait(false)).Task!.Id;
            List<Collector> subscribers = new List<Collector>();
            go.TrySetResult(true);
            for (int i = 0; i < 5; i++)
            {
                subscribers.Add(new Collector((taskId, token) => server.SubscribeToTaskAsync(new SubscribeToTaskRequest { Id = taskId }, token), id, ct));
                await Task.Delay(7, ct).ConfigureAwait(false);
            }

            foreach (Collector subscriber in subscribers)
            {
                await subscriber.WaitForEndAsync().ConfigureAwait(false);
                List<string> artifacts = (subscriber.Events[0].Task!.Artifacts ?? new List<Artifact>()).Select(artifact => artifact.ArtifactId)
                    .Concat(subscriber.Events.Where(item => item.ArtifactUpdate != null).Select(item => item.ArtifactUpdate!.Artifact.ArtifactId)).ToList();
                TestAssert.Equal(String.Join(",", Enumerable.Range(0, 10).Select(i => "a" + i)), String.Join(",", artifacts), "Order and completeness: " + String.Join(",", artifacts));
            }
        }

        private static async Task GatesReleasedAsync(CancellationToken ct)
        {
            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) => await updater.CompleteAsync(token: token).ConfigureAwait(false));
            using A2AHttpServer server = new A2AHttpServer("localhost", TestPorts.GetFreePort(), A2ABindingFixture.CreateCard("http://localhost"), agent);
            for (int i = 0; i < 50; i++) await server.SendMessageAsync(A2ABindingFixture.Request("go"), false, ct).ConfigureAwait(false);
            TestAssert.Equal(0, CountOf(server.Endpoint, "_Gates", "Count"), "No gate is kept after the tasks finish.");
        }

        // The size of a private collection of the endpoint, read by reflection: what is kept per task is not visible in the
        // public API.
        internal static int CountOf(object owner, string field, string property)
        {
            object value = owner.GetType().GetField(field, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(owner)
                ?? throw new InvalidOperationException($"{owner.GetType().Name} has no field {field}.");
            return (int)value.GetType().GetProperty(property, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!.GetValue(value)!;
        }

        private static async Task<HttpResponseMessage> PostStreamAsync(A2ABindingFixture fixture, CancellationToken ct)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, fixture.BaseUrl + "/message:stream")
            {
                Content = new StringContent("{\"message\":{\"role\":\"ROLE_USER\",\"messageId\":\"m\",\"parts\":[{\"text\":\"go\"}]}}", Encoding.UTF8, "application/json")
            };
            return await fixture.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }

        private static async Task<string> StartTaskAsync(A2ABindingFixture fixture, CancellationToken ct)
        {
            SendMessageResponse accepted = await fixture.SendAsync(A2ABindingFixture.Request("go", returnImmediately: true), ct).ConfigureAwait(false);
            return accepted.Task!.Id;
        }

        private static async Task WaitForStateAsync(A2ABindingFixture fixture, string id, TaskState state, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow + _Wait;
            while (DateTime.UtcNow < deadline)
            {
                if ((await fixture.GetAsync(id, ct).ConfigureAwait(false)).Status.State == state) return;
                await Task.Delay(10, ct).ConfigureAwait(false);
            }

            throw new TimeoutException($"The task did not reach {state}.");
        }

        internal static async Task<A2AProtocolException> FailureAsync(IAsyncEnumerable<StreamResponse> stream)
        {
            Task<A2AProtocolException?> run = Task.Run(async () =>
            {
                try
                {
                    await foreach (StreamResponse item in stream.ConfigureAwait(false))
                    {
                    }

                    return null;
                }
                catch (A2AProtocolException ex)
                {
                    return ex;
                }
            });
            return await run.WaitAsync(_Wait).ConfigureAwait(false) ?? throw new InvalidOperationException("The stream should have failed.");
        }

        // A compact form of a stream: states of status updates, artifact IDs, and "task:" plus the state of snapshots.
        private static string Describe(IEnumerable<StreamResponse> events)
        {
            return String.Join(",", events.Select(item =>
                item.Task != null ? "task:" + item.Task.Status.State :
                item.StatusUpdate != null ? item.StatusUpdate.Status.State.ToString() :
                item.ArtifactUpdate != null ? item.ArtifactUpdate.Artifact.ArtifactId : "message"));
        }

        private static TaskCompletionSource<bool> NewSignal()
        {
            return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "a2a", "a2a-streams" });
        }

        // Reads a stream in the background and lets the test wait for events and for the end.
        private sealed class Collector
        {
            private readonly List<StreamResponse> _Events = new List<StreamResponse>();
            private readonly Task _Run;

            public Collector(Func<string, CancellationToken, IAsyncEnumerable<StreamResponse>> open, string taskId, CancellationToken token)
            {
                _Run = Task.Run(async () =>
                {
                    await foreach (StreamResponse item in open(taskId, token).ConfigureAwait(false))
                    {
                        lock (_Events) _Events.Add(item);
                    }
                }, token);
            }

            public List<StreamResponse> Events
            {
                get
                {
                    lock (_Events) return _Events.ToList();
                }
            }

            public async Task WaitForAsync(int count)
            {
                DateTime deadline = DateTime.UtcNow + _Wait;
                while (Events.Count < count)
                {
                    if (_Run.IsFaulted) await _Run.ConfigureAwait(false);
                    if (DateTime.UtcNow > deadline) throw new TimeoutException($"Only {Events.Count} of {count} events arrived.");
                    await Task.Delay(5).ConfigureAwait(false);
                }
            }

            public async Task WaitForEndAsync()
            {
                try
                {
                    await _Run.WaitAsync(_Wait).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    throw new TimeoutException("The stream did not end: " + Describe(Events));
                }
            }
        }
    }
}
