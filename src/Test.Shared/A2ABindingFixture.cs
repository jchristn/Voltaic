namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.A2A;

    /// <summary>
    /// One agent served on one A2A binding (<c>jsonrpc</c>, <c>http+json</c>, or <c>grpc</c>) with the matching Voltaic
    /// client, so a scenario runs unchanged on all three.
    /// </summary>
    internal sealed class A2ABindingFixture : IAsyncDisposable
    {
        private readonly A2AClient? _JsonRpc;
        private readonly A2AHttpJsonClient? _Rest;
        private readonly A2AGrpcClient? _Grpc;

        private A2ABindingFixture(string binding, int port, A2AHttpServer? http, A2AGrpcServer? grpc, HttpClient client)
        {
            Binding = binding;
            Port = port;
            HttpServer = http;
            GrpcServer = grpc;
            Http = client;
            if (binding == "jsonrpc") _JsonRpc = new A2AClient(BaseUrl + "/a2a", client);
            else if (binding == "http+json") _Rest = new A2AHttpJsonClient(BaseUrl, client);
            else _Grpc = new A2AGrpcClient(BaseUrl, client);
        }

        /// <summary>
        /// Every binding.
        /// </summary>
        public static IReadOnlyList<string> Bindings { get; } = new[] { "jsonrpc", "http+json", "grpc" };

        public string Binding { get; }

        public int Port { get; }

        public string BaseUrl => $"http://localhost:{Port}";

        public HttpClient Http { get; }

        public A2AHttpServer? HttpServer { get; }

        public A2AGrpcServer? GrpcServer { get; }

        public static async Task<A2ABindingFixture> StartAsync(
            string binding,
            IA2AAgentHandler handler,
            CancellationToken token,
            Action<AgentCard>? card = null,
            Action<A2AHttpServer>? http = null,
            Action<A2AGrpcServer>? grpc = null,
            HttpMessageHandler? transport = null,
            IA2ATaskStore? store = null)
        {
            AppContext.SetSwitch("System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);
            int port = TestPorts.GetFreePort();
            AgentCard agentCard = CreateCard($"http://localhost:{port}");
            card?.Invoke(agentCard);
            HttpClient client = new HttpClient(transport ?? new SocketsHttpHandler { EnableMultipleHttp2Connections = true }) { Timeout = TimeSpan.FromSeconds(30) };
            if (binding == "grpc")
            {
                A2AGrpcServer server = new A2AGrpcServer("localhost", port, agentCard, handler, store);
                grpc?.Invoke(server);
                await server.StartAsync(token).ConfigureAwait(false);
                return new A2ABindingFixture(binding, port, null, server, client);
            }
            else
            {
                A2AHttpServer server = new A2AHttpServer("localhost", port, agentCard, handler, store);
                http?.Invoke(server);
                await server.StartAsync(token).ConfigureAwait(false);
                return new A2ABindingFixture(binding, port, server, null, client);
            }
        }

        public static AgentCard CreateCard(string baseUrl)
        {
            return new AgentCard
            {
                Name = "Binding Test Agent",
                Description = "Runs a test script.",
                Version = "1.0.0",
                SupportedInterfaces = new List<AgentInterface>
                {
                    new AgentInterface { Url = baseUrl + "/a2a", ProtocolBinding = "JSONRPC", ProtocolVersion = A2AProtocol.ProtocolVersion }
                },
                Capabilities = new AgentCapabilities { Streaming = true, PushNotifications = true, ExtendedAgentCard = true },
                Skills = new List<AgentSkill> { new AgentSkill { Id = "script", Name = "Script", Description = "Runs a script.", Tags = new List<string> { "test" } } },
                DefaultInputModes = new List<string> { "text/plain" },
                DefaultOutputModes = new List<string> { "text/plain" }
            };
        }

        public static SendMessageRequest Request(string text, string? taskId = null, bool returnImmediately = false)
        {
            return new SendMessageRequest
            {
                Message = new Message
                {
                    Role = Role.User,
                    MessageId = Guid.NewGuid().ToString("N"),
                    TaskId = taskId,
                    Parts = new List<Part> { Part.FromText(text) }
                },
                Configuration = returnImmediately ? new SendMessageConfiguration { ReturnImmediately = true } : null
            };
        }

        public Task<SendMessageResponse> SendAsync(SendMessageRequest request, CancellationToken token)
        {
            return _JsonRpc?.SendMessageAsync(request, token) ?? _Rest?.SendMessageAsync(request, token) ?? _Grpc!.SendMessageAsync(request, token);
        }

        public IAsyncEnumerable<StreamResponse> StreamAsync(SendMessageRequest request, CancellationToken token)
        {
            return _JsonRpc?.SendStreamingMessageAsync(request, token) ?? _Rest?.SendStreamingMessageAsync(request, token) ?? _Grpc!.SendStreamingMessageAsync(request, token);
        }

        public IAsyncEnumerable<StreamResponse> SubscribeAsync(string taskId, CancellationToken token)
        {
            SubscribeToTaskRequest request = new SubscribeToTaskRequest { Id = taskId };
            return _JsonRpc?.SubscribeToTaskAsync(request, token) ?? _Rest?.SubscribeToTaskAsync(request, token) ?? _Grpc!.SubscribeToTaskAsync(request, token);
        }

        public Task<AgentTask> GetAsync(string taskId, CancellationToken token)
        {
            GetTaskRequest request = new GetTaskRequest { Id = taskId };
            return _JsonRpc?.GetTaskAsync(request, token) ?? _Rest?.GetTaskAsync(request, token) ?? _Grpc!.GetTaskAsync(request, token);
        }

        public Task<ListTasksResponse> ListAsync(CancellationToken token)
        {
            ListTasksRequest request = new ListTasksRequest();
            return _JsonRpc?.ListTasksAsync(request, token) ?? _Rest?.ListTasksAsync(request, token) ?? _Grpc!.ListTasksAsync(request, token);
        }

        public Task<AgentTask> CancelAsync(string taskId, CancellationToken token)
        {
            CancelTaskRequest request = new CancelTaskRequest { Id = taskId };
            return _JsonRpc?.CancelTaskAsync(request, token) ?? _Rest?.CancelTaskAsync(request, token) ?? _Grpc!.CancelTaskAsync(request, token);
        }

        public Task<ListTaskPushNotificationConfigResponse> ListPushConfigsAsync(string taskId, CancellationToken token)
        {
            ListTaskPushNotificationConfigRequest request = new ListTaskPushNotificationConfigRequest { TaskId = taskId };
            return _JsonRpc?.ListTaskPushNotificationConfigAsync(request, token) ?? _Rest?.ListTaskPushNotificationConfigAsync(request, token) ?? _Grpc!.ListTaskPushNotificationConfigAsync(request, token);
        }

        public Task<AgentCard> GetExtendedCardAsync(CancellationToken token)
        {
            GetExtendedAgentCardRequest request = new GetExtendedAgentCardRequest();
            return _JsonRpc?.GetExtendedAgentCardAsync(request, token) ?? _Rest?.GetExtendedAgentCardAsync(request, token) ?? _Grpc!.GetExtendedAgentCardAsync(request, token);
        }

        public ValueTask DisposeAsync()
        {
            _JsonRpc?.Dispose();
            _Rest?.Dispose();
            _Grpc?.Dispose();
            HttpServer?.Dispose();
            GrpcServer?.Dispose();
            Http.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
