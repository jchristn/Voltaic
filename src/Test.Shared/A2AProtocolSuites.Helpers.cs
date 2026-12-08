namespace Test.Shared
{
    using System.Net;
    using System.Net.Http;
    using System.Net.NetworkInformation;
    using System.Text;
    using System.Text.Json;
    using Touchstone.Core;
    using Voltaic.A2A;
    using Voltaic.Core;

    public static partial class A2AProtocolSuites
    {
        private static SendMessageRequest ContinueTask(string taskId, string text)
        {
            SendMessageRequest request = CreateMessageRequest(text);
            request.Message.TaskId = taskId;
            return request;
        }

        private static async Task<A2AProtocolException?> CaptureAsync<T>(Func<Task<T>> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                return null;
            }
            catch (A2AProtocolException ex)
            {
                return ex;
            }
        }

        private static async Task<HttpStatusCode> GetStatusWithRetryAsync(HttpClient http, string url, CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (true)
            {
                try
                {
                    using HttpResponseMessage response = await http.GetAsync(url, token).ConfigureAwait(false);
                    return response.StatusCode;
                }
                catch (HttpRequestException) when (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(50, token).ConfigureAwait(false);
                }
            }
        }

        private sealed class StepAgent : IA2AAgentHandler
        {
            public async Task ExecuteAsync(A2ARequestContext context, A2AAgentEventQueue eventQueue, CancellationToken token)
            {
                A2ATaskUpdater updater = new A2ATaskUpdater(eventQueue, context.TaskId, context.ContextId);
                if (!context.IsContinuation)
                {
                    await updater.SubmitAsync(token: token).ConfigureAwait(false);
                }

                await updater.StartAsync(token: token).ConfigureAwait(false);
            }
        }

        private sealed class ThrowingAgent : IA2AAgentHandler
        {
            public Task ExecuteAsync(A2ARequestContext context, A2AAgentEventQueue eventQueue, CancellationToken token)
            {
                throw new InvalidOperationException("connection string db-password=hunter2 is wrong");
            }
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "a2a", "protocol", "matrix" });
        }

        private static AgentCard CreateCard(string endpointUrl, string name = "Voltaic Test Agent")
        {
            return new AgentCard
            {
                Name = name,
                Description = "A test A2A agent.",
                Version = "1.0.0",
                SupportedInterfaces = new List<AgentInterface>
                {
                    new AgentInterface
                    {
                        Url = endpointUrl,
                        ProtocolBinding = "JSONRPC",
                        ProtocolVersion = A2AProtocol.ProtocolVersion
                    }
                },
                Capabilities = new AgentCapabilities
                {
                    Streaming = true,
                    PushNotifications = true,
                    StateTransitionHistory = true,
                    ExtendedAgentCard = true
                },
                Skills = new List<AgentSkill>
                {
                    new AgentSkill
                    {
                        Id = "echo",
                        Name = "Echo",
                        Description = "Echoes text.",
                        Tags = new List<string> { "test" }
                    }
                },
                DefaultInputModes = new List<string> { "text/plain" },
                DefaultOutputModes = new List<string> { "text/plain" }
            };
        }

        private static SendMessageRequest CreateMessageRequest(string text)
        {
            return new SendMessageRequest
            {
                Message = new Message
                {
                    Role = Role.User,
                    MessageId = Guid.NewGuid().ToString("N"),
                    Parts = new List<Part> { Part.FromText(text) }
                }
            };
        }

        private static object? ParseJsonValue(string json)
        {
            return JsonSerializer.Deserialize<object?>(json, A2AJson.DefaultOptions);
        }

        private static T? MetaValue<T>(object? value)
        {
            return value == null ? default : JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, A2AJson.DefaultOptions), A2AJson.DefaultOptions);
        }

        private sealed class EchoAgent : IA2AAgentHandler
        {
            public async Task ExecuteAsync(A2ARequestContext context, A2AAgentEventQueue eventQueue, CancellationToken token)
            {
                A2ATaskUpdater updater = new A2ATaskUpdater(eventQueue, context.TaskId, context.ContextId);
                await updater.SubmitAsync(token: token).ConfigureAwait(false);
                await updater.StartAsync(token: token).ConfigureAwait(false);

                string text = context.Message.Parts.FirstOrDefault()?.Text ?? string.Empty;
                Message response = new Message
                {
                    Role = Role.Agent,
                    MessageId = Guid.NewGuid().ToString("N"),
                    TaskId = context.TaskId,
                    ContextId = context.ContextId,
                    Parts = new List<Part> { Part.FromText("echo:" + text) }
                };

                await updater.AddArtifactAsync(new Artifact
                {
                    ArtifactId = "echo-result",
                    Name = "Echo Result",
                    Parts = new List<Part> { Part.FromText(text) }
                }, token: token).ConfigureAwait(false);
                await updater.CompleteAsync(response, token).ConfigureAwait(false);
            }
        }

        private sealed class SlowAgent : IA2AAgentHandler
        {
            public async Task ExecuteAsync(A2ARequestContext context, A2AAgentEventQueue eventQueue, CancellationToken token)
            {
                A2ATaskUpdater updater = new A2ATaskUpdater(eventQueue, context.TaskId, context.ContextId);
                await Task.Delay(250, token).ConfigureAwait(false);
                Message response = new Message
                {
                    Role = Role.Agent,
                    MessageId = Guid.NewGuid().ToString("N"),
                    TaskId = context.TaskId,
                    ContextId = context.ContextId,
                    Parts = new List<Part> { Part.FromText("done") }
                };
                await updater.CompleteAsync(response, token).ConfigureAwait(false);
            }
        }

        private sealed class WorkingOnlyAgent : IA2AAgentHandler
        {
            public async Task ExecuteAsync(A2ARequestContext context, A2AAgentEventQueue eventQueue, CancellationToken token)
            {
                A2ATaskUpdater updater = new A2ATaskUpdater(eventQueue, context.TaskId, context.ContextId);
                await updater.SubmitAsync(token: token).ConfigureAwait(false);
                await updater.StartAsync(token: token).ConfigureAwait(false);
            }
        }

        private sealed class CapturingAuthAgent : IA2AAgentHandler
        {
            public volatile bool Invoked;
            public volatile bool PrincipalWasNull;
            public string? Principal;
            public string? TenantId;

            public async Task ExecuteAsync(A2ARequestContext context, A2AAgentEventQueue eventQueue, CancellationToken token)
            {
                Invoked = true;
                Principal = context.Principal;
                PrincipalWasNull = context.Principal == null;
                TenantId = context.Claims != null && context.Claims.TryGetValue("tenantId", out string? tenant) ? tenant : null;

                A2ATaskUpdater updater = new A2ATaskUpdater(eventQueue, context.TaskId, context.ContextId);
                await updater.SubmitAsync(token: token).ConfigureAwait(false);
                await updater.StartAsync(token: token).ConfigureAwait(false);
                Message response = new Message
                {
                    Role = Role.Agent,
                    MessageId = Guid.NewGuid().ToString("N"),
                    TaskId = context.TaskId,
                    ContextId = context.ContextId,
                    Parts = new List<Part> { Part.FromText("done") }
                };
                await updater.CompleteAsync(response, token).ConfigureAwait(false);
            }
        }

        private sealed class A2ATestFixture : IAsyncDisposable
        {
            private readonly A2AHttpServer _Server;
            private readonly CancellationTokenSource _TokenSource;

            private A2ATestFixture(A2AHttpServer server, int port, CancellationTokenSource tokenSource)
            {
                _Server = server;
                _TokenSource = tokenSource;
                Port = port;
                Client = new HttpClient();
            }

            public int Port { get; }

            public HttpClient Client { get; }

            public string BaseUrl => $"http://localhost:{Port}";

            public string EndpointUrl => $"{BaseUrl}/a2a";

            public static async Task<A2ATestFixture> StartAsync(CancellationToken token, IA2AAgentHandler? handler = null, Action<A2AHttpServer>? configure = null)
            {
                int port = TestPorts.GetFreePort();
                string endpointUrl = $"http://localhost:{port}/a2a";
                AgentCard card = CreateCard(endpointUrl);
                A2AHttpServer server = new A2AHttpServer("localhost", port, card, handler ?? new EchoAgent())
                {
                    ExtendedAgentCard = CreateCard(endpointUrl, "Voltaic Extended Agent")
                };
                configure?.Invoke(server);
                CancellationTokenSource tokenSource = CancellationTokenSource.CreateLinkedTokenSource(token);
                await server.StartAsync(tokenSource.Token).ConfigureAwait(false);

                A2ATestFixture fixture = new A2ATestFixture(server, port, tokenSource);
                await fixture.WaitUntilReadyAsync(token).ConfigureAwait(false);
                return fixture;
            }

            public async ValueTask DisposeAsync()
            {
                _Server.Stop();
                _TokenSource.Cancel();
                Client.Dispose();
                await Task.Delay(50).ConfigureAwait(false);
                _TokenSource.Dispose();
                _Server.Dispose();
            }

            private async Task WaitUntilReadyAsync(CancellationToken token)
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        using HttpResponseMessage response = await Client.GetAsync($"{BaseUrl}{A2AProtocol.AgentCardPath}", token).ConfigureAwait(false);
                        if (response.StatusCode == HttpStatusCode.OK)
                        {
                            return;
                        }
                    }
                    catch
                    {
                    }

                    await Task.Delay(50, token).ConfigureAwait(false);
                }

                throw new TimeoutException("A2A test server did not become ready.");
            }
        }

        private static List<IPAddress> ListenerAddresses(int port)
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Where(endpoint => endpoint.Port == port)
                .Select(endpoint => endpoint.Address)
                .ToList();
        }

        private static List<string> Snapshot(List<string> items)
        {
            lock (items)
            {
                return new List<string>(items);
            }
        }

        private sealed class A2AGrpcTestFixture : IAsyncDisposable
        {
            private readonly A2AGrpcServer _Server;
            private readonly CancellationTokenSource _TokenSource;

            private A2AGrpcTestFixture(A2AGrpcServer server, int port, CancellationTokenSource tokenSource)
            {
                _Server = server;
                _TokenSource = tokenSource;
                Port = port;
                Client = new HttpClient(new SocketsHttpHandler { EnableMultipleHttp2Connections = true });
            }

            public int Port { get; }

            public HttpClient Client { get; }

            public string BaseUrl => $"http://localhost:{Port}";

            public static async Task<A2AGrpcTestFixture> StartAsync(
                CancellationToken token,
                IA2AAgentHandler? handler = null,
                bool blockRpcWithAuthentication = false,
                Action<A2AGrpcServer>? configure = null)
            {
                AppContext.SetSwitch("System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);

                int port = TestPorts.GetFreePort();
                string baseUrl = $"http://localhost:{port}";
                AgentCard card = CreateCard(baseUrl);
                AddGrpcInterface(card, baseUrl);
                AgentCard extendedCard = CreateCard(baseUrl, "Voltaic Extended Agent");
                AddGrpcInterface(extendedCard, baseUrl);

                A2AGrpcServer server = new A2AGrpcServer("localhost", port, card, handler ?? new EchoAgent())
                {
                    ExtendedAgentCard = extendedCard
                };
                if (blockRpcWithAuthentication)
                {
                    server.AuthenticationHandler = _ => Task.FromResult(new AuthenticationResult
                    {
                        IsAuthenticated = false,
                        StatusCode = 403,
                        ErrorMessage = "blocked"
                    });
                }

                configure?.Invoke(server);

                CancellationTokenSource tokenSource = CancellationTokenSource.CreateLinkedTokenSource(token);
                await server.StartAsync(tokenSource.Token).ConfigureAwait(false);

                A2AGrpcTestFixture fixture = new A2AGrpcTestFixture(server, port, tokenSource);
                await fixture.WaitUntilReadyAsync(token).ConfigureAwait(false);
                return fixture;
            }

            public async ValueTask DisposeAsync()
            {
                _Server.Stop();
                _TokenSource.Cancel();
                Client.Dispose();
                await Task.Delay(50).ConfigureAwait(false);
                _TokenSource.Dispose();
                _Server.Dispose();
            }

            private async Task WaitUntilReadyAsync(CancellationToken token)
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        using HttpResponseMessage response = await Client.GetAsync($"{BaseUrl}{A2AProtocol.AgentCardPath}", token).ConfigureAwait(false);
                        if (response.StatusCode == HttpStatusCode.OK)
                        {
                            return;
                        }
                    }
                    catch
                    {
                    }

                    await Task.Delay(50, token).ConfigureAwait(false);
                }

                throw new TimeoutException("A2A gRPC test server did not become ready.");
            }
        }

        private static void AddGrpcInterface(AgentCard card, string endpointUrl)
        {
            card.SupportedInterfaces.Add(new AgentInterface
            {
                Url = endpointUrl,
                ProtocolBinding = "GRPC",
                ProtocolVersion = A2AProtocol.ProtocolVersion
            });
        }

        private static async Task<AgentTask> WaitForTaskStateAsync(A2AClient client, string taskId, TaskState state, CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                AgentTask task = await client.GetTaskAsync(new GetTaskRequest { Id = taskId }, token).ConfigureAwait(false);
                if (task.Status.State == state)
                {
                    return task;
                }

                await Task.Delay(50, token).ConfigureAwait(false);
            }

            throw new TimeoutException($"Task '{taskId}' did not reach state '{state}'.");
        }
    }
}
