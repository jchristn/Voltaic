namespace Test.Shared
{
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using Touchstone.Core;
    using Voltaic.A2A;
    using Voltaic.Core;

    public static partial class A2AProtocolSuites
    {
        public static TestSuiteDescriptor ProtocolAndTransports()
        {
            const string suiteId = "A2A.Protocol";

            return new TestSuiteDescriptor(
                suiteId,
                "A2A Protocol and Transport Matrix",
                new List<TestCaseDescriptor>
                {
                    Case(suiteId, "AgentCardSerializesV1Shape", "AgentCard serializes with v1 interface and capability shape", ct =>
                    {
                        AgentCard card = CreateCard("http://localhost/a2a");
                        string json = JsonSerializer.Serialize(card, A2AJson.DefaultOptions);
                        JsonProbe root = JsonProbe.Parse(json);

                        TestAssert.Equal("Voltaic Test Agent", root.Get("name").String());
                        TestAssert.Equal("1.0", root.Get("supportedInterfaces")[0].Get("protocolVersion").String());
                        TestAssert.Equal("JSONRPC", root.Get("supportedInterfaces")[0].Get("protocolBinding").String());
                        TestAssert.True(root.Get("capabilities").Get("streaming").Bool(), "Streaming should serialize.");
                        return Task.CompletedTask;
                    }),

                    Case(suiteId, "TaskStateAndRoleUseA2AWireNames", "A2A enums use official wire names", ct =>
                    {
                        Message message = new Message
                        {
                            Role = Role.Agent,
                            MessageId = "m1",
                            Parts = new List<Part> { Part.FromText("done") }
                        };
                        TaskStatus status = new TaskStatus { State = TaskState.Completed, Message = message };
                        string json = JsonSerializer.Serialize(status, A2AJson.DefaultOptions);
                        JsonProbe document = JsonProbe.Parse(json);
                        TestAssert.Equal("TASK_STATE_COMPLETED", document.Get("state").String());
                        TestAssert.Equal("ROLE_AGENT", document.Get("message").Get("role").String());
                        return Task.CompletedTask;
                    }),

                    Case(suiteId, "AgentCardResolverFetchesWellKnownCard", "A2ACardResolver fetches public Agent Card", async ct =>
                    {
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct).ConfigureAwait(false);
                        A2ACardResolver resolver = new A2ACardResolver(fixture.Client);
                        AgentCard card = await resolver.GetAgentCardAsync(fixture.BaseUrl, ct).ConfigureAwait(false);

                        TestAssert.Equal("Voltaic Test Agent", card.Name);
                        TestAssert.Equal(fixture.EndpointUrl, card.SupportedInterfaces[0].Url);
                    }),

                    Case(suiteId, "JsonRpcSendMessageAndGetTask", "A2A JSON-RPC client sends a message and reads the projected task", async ct =>
                    {
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct).ConfigureAwait(false);
                        using A2AClient client = new A2AClient(fixture.EndpointUrl, fixture.Client);

                        SendMessageResponse response = await client.SendMessageAsync(CreateMessageRequest("hello"), ct).ConfigureAwait(false);
                        TestAssert.NotNull(response.Task, "SendMessage should return a task.");
                        TestAssert.Equal(TaskState.Completed, response.Task!.Status.State);

                        AgentTask task = await client.GetTaskAsync(new GetTaskRequest { Id = response.Task.Id }, ct).ConfigureAwait(false);
                        TestAssert.Equal(TaskState.Completed, task.Status.State);
                        TestAssert.True(task.History?.Count >= 2, "Task history should include user and agent messages.");
                    }),

                    Case(suiteId, "JsonRpcStreamingMessageUsesSse", "A2A streaming JSON-RPC returns SSE task updates", async ct =>
                    {
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct).ConfigureAwait(false);
                        using A2AClient client = new A2AClient(fixture.EndpointUrl, fixture.Client);

                        List<StreamResponse> events = new List<StreamResponse>();
                        await foreach (StreamResponse item in client.SendStreamingMessageAsync(CreateMessageRequest("stream"), ct))
                        {
                            events.Add(item);
                        }

                        TestAssert.True(events.Any(item => item.StatusUpdate?.Status.State == TaskState.Working), "Stream should include working status.");
                        TestAssert.True(events.Any(item => item.StatusUpdate?.Status.State == TaskState.Completed), "Stream should include completed status.");
                    }),

                    Case(suiteId, "RestSendMessageAndGetTask", "A2A HTTP+JSON REST routes use the same task projection", async ct =>
                    {
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct).ConfigureAwait(false);
                        string requestJson = JsonSerializer.Serialize(CreateMessageRequest("rest"), A2AJson.DefaultOptions);
                        using HttpResponseMessage sendResponse = await fixture.Client.PostAsync(
                            $"{fixture.BaseUrl}/message:send",
                            new StringContent(requestJson, Encoding.UTF8, "application/json"),
                            ct).ConfigureAwait(false);

                        string sendBody = await sendResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        TestAssert.Equal(HttpStatusCode.OK, sendResponse.StatusCode);
                        SendMessageResponse? response = JsonSerializer.Deserialize<SendMessageResponse>(sendBody, A2AJson.DefaultOptions);
                        TestAssert.NotNull(response?.Task, "REST send should return a task.");

                        using HttpResponseMessage getResponse = await fixture.Client.GetAsync($"{fixture.BaseUrl}/tasks/{response!.Task!.Id}", ct).ConfigureAwait(false);
                        string getBody = await getResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        AgentTask? task = JsonSerializer.Deserialize<AgentTask>(getBody, A2AJson.DefaultOptions);
                        TestAssert.Equal(TaskState.Completed, task!.Status.State);
                    }),

                    Case(suiteId, "PushNotificationConfigCrud", "A2A push notification configuration APIs create, get, list, and delete configs", async ct =>
                    {
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct).ConfigureAwait(false);
                        using A2AClient client = new A2AClient(fixture.EndpointUrl, fixture.Client);
                        string taskPush = (await client.SendMessageAsync(CreateMessageRequest("push-crud"), ct).ConfigureAwait(false)).Task!.Id;

                        TaskPushNotificationConfig created = await client.CreateTaskPushNotificationConfigAsync(new CreateTaskPushNotificationConfigRequest
                        {
                            TaskId = taskPush,
                            ConfigId = "webhook",
                            Config = new PushNotificationConfig
                            {
                                Url = "https://example.com/webhook",
                                Token = "token"
                            }
                        }, ct).ConfigureAwait(false);

                        TestAssert.Equal("webhook", created.Id);
                        TaskPushNotificationConfig fetched = await client.GetTaskPushNotificationConfigAsync(new GetTaskPushNotificationConfigRequest
                        {
                            TaskId = taskPush,
                            ConfigId = "webhook"
                        }, ct).ConfigureAwait(false);
                        TestAssert.Equal("https://example.com/webhook", fetched.PushNotificationConfig.Url);

                        ListTaskPushNotificationConfigResponse list = await client.ListTaskPushNotificationConfigAsync(new ListTaskPushNotificationConfigRequest
                        {
                            TaskId = taskPush
                        }, ct).ConfigureAwait(false);
                        TestAssert.Equal(1, list.Configs.Count);

                        await client.DeleteTaskPushNotificationConfigAsync(new DeleteTaskPushNotificationConfigRequest
                        {
                            TaskId = taskPush,
                            ConfigId = "webhook"
                        }, ct).ConfigureAwait(false);
                        ListTaskPushNotificationConfigResponse afterDelete = await client.ListTaskPushNotificationConfigAsync(new ListTaskPushNotificationConfigRequest
                        {
                            TaskId = taskPush
                        }, ct).ConfigureAwait(false);
                        TestAssert.Equal(0, afterDelete.Configs.Count);
                    }),

                    Case(suiteId, "ExtendedAgentCardJsonRpcAndRest", "A2A extended Agent Card is available through JSON-RPC and REST", async ct =>
                    {
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct).ConfigureAwait(false);
                        using A2AClient client = new A2AClient(fixture.EndpointUrl, fixture.Client);

                        AgentCard rpcCard = await client.GetExtendedAgentCardAsync(new GetExtendedAgentCardRequest(), ct).ConfigureAwait(false);
                        TestAssert.Equal("Voltaic Extended Agent", rpcCard.Name);

                        using HttpResponseMessage response = await fixture.Client.GetAsync($"{fixture.BaseUrl}/extendedAgentCard", ct).ConfigureAwait(false);
                        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        AgentCard? restCard = JsonSerializer.Deserialize<AgentCard>(body, A2AJson.DefaultOptions);
                        TestAssert.Equal("Voltaic Extended Agent", restCard!.Name);
                    }),

                    Case(suiteId, "HttpJsonClientCoversRestBinding", "A2A HTTP+JSON client covers REST send, stream, task, push config, and extended card routes", async ct =>
                    {
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct).ConfigureAwait(false);
                        using A2AHttpJsonClient client = new A2AHttpJsonClient(fixture.BaseUrl, fixture.Client);

                        SendMessageResponse response = await client.SendMessageAsync(CreateMessageRequest("http-json"), ct).ConfigureAwait(false);
                        TestAssert.NotNull(response.Task, "HTTP+JSON send should return a task.");
                        TestAssert.Equal(TaskState.Completed, response.Task!.Status.State);

                        AgentTask task = await client.GetTaskAsync(new GetTaskRequest { Id = response.Task.Id }, ct).ConfigureAwait(false);
                        TestAssert.Equal(TaskState.Completed, task.Status.State);

                        List<StreamResponse> stream = new List<StreamResponse>();
                        await foreach (StreamResponse item in client.SendStreamingMessageAsync(CreateMessageRequest("http-json-stream"), ct))
                        {
                            stream.Add(item);
                        }

                        TestAssert.True(stream.Any(item => item.StatusUpdate?.Status.State == TaskState.Completed), "HTTP+JSON stream should include completed status.");

                        TaskPushNotificationConfig created = await client.CreateTaskPushNotificationConfigAsync(new CreateTaskPushNotificationConfigRequest
                        {
                            TaskId = response.Task.Id,
                            Config = new PushNotificationConfig
                            {
                                Id = "rest-client",
                                Url = "https://example.com/a2a"
                            }
                        }, ct).ConfigureAwait(false);
                        TestAssert.Equal("rest-client", created.Id);

                        TaskPushNotificationConfig fetched = await client.GetTaskPushNotificationConfigAsync(new GetTaskPushNotificationConfigRequest
                        {
                            TaskId = response.Task.Id,
                            ConfigId = "rest-client"
                        }, ct).ConfigureAwait(false);
                        TestAssert.Equal("https://example.com/a2a", fetched.PushNotificationConfig.Url);

                        ListTaskPushNotificationConfigResponse configs = await client.ListTaskPushNotificationConfigAsync(new ListTaskPushNotificationConfigRequest
                        {
                            TaskId = response.Task.Id
                        }, ct).ConfigureAwait(false);
                        TestAssert.Equal(1, configs.Configs.Count);

                        await client.DeleteTaskPushNotificationConfigAsync(new DeleteTaskPushNotificationConfigRequest
                        {
                            TaskId = response.Task.Id,
                            ConfigId = "rest-client"
                        }, ct).ConfigureAwait(false);

                        AgentCard extended = await client.GetExtendedAgentCardAsync(new GetExtendedAgentCardRequest(), ct).ConfigureAwait(false);
                        TestAssert.Equal("Voltaic Extended Agent", extended.Name);
                    }),

                    Case(suiteId, "GrpcClientServerCoversA2AService", "A2A gRPC client and Watson server cover message, task, push config, and extended card RPCs", async ct =>
                    {
                        await using A2AGrpcTestFixture fixture = await A2AGrpcTestFixture.StartAsync(ct).ConfigureAwait(false);
                        using A2AGrpcClient client = new A2AGrpcClient(fixture.BaseUrl, fixture.Client);

                        SendMessageResponse response = await client.SendMessageAsync(CreateMessageRequest("grpc"), ct).ConfigureAwait(false);
                        TestAssert.NotNull(response.Task, "gRPC SendMessage should return a task.");
                        TestAssert.Equal(TaskState.Completed, response.Task!.Status.State);

                        AgentTask task = await client.GetTaskAsync(new GetTaskRequest { Id = response.Task.Id }, ct).ConfigureAwait(false);
                        TestAssert.Equal(TaskState.Completed, task.Status.State);
                        TestAssert.True(task.Artifacts?.Any(artifact => artifact.ArtifactId == "echo-result") == true, "gRPC task projection should include artifacts.");

                        ListTasksResponse list = await client.ListTasksAsync(new ListTasksRequest { Status = TaskState.Completed }, ct).ConfigureAwait(false);
                        TestAssert.True(list.Tasks.Any(item => item.Id == response.Task.Id), "gRPC ListTasks should include the completed task.");

                        List<StreamResponse> stream = new List<StreamResponse>();
                        await foreach (StreamResponse item in client.SendStreamingMessageAsync(CreateMessageRequest("grpc-stream"), ct))
                        {
                            stream.Add(item);
                        }

                        TestAssert.True(stream.Any(item => item.StatusUpdate?.Status.State == TaskState.Working), "gRPC stream should include working status.");
                        TestAssert.True(stream.Any(item => item.StatusUpdate?.Status.State == TaskState.Completed), "gRPC stream should include completed status.");

                        TaskPushNotificationConfig created = await client.CreateTaskPushNotificationConfigAsync(new CreateTaskPushNotificationConfigRequest
                        {
                            TaskId = response.Task.Id,
                            ConfigId = "grpc-webhook",
                            Config = new PushNotificationConfig
                            {
                                Url = "https://example.com/grpc",
                                Token = "grpc-token"
                            }
                        }, ct).ConfigureAwait(false);
                        TestAssert.Equal("grpc-webhook", created.Id);

                        TaskPushNotificationConfig fetched = await client.GetTaskPushNotificationConfigAsync(new GetTaskPushNotificationConfigRequest
                        {
                            TaskId = response.Task.Id,
                            ConfigId = "grpc-webhook"
                        }, ct).ConfigureAwait(false);
                        TestAssert.Equal("https://example.com/grpc", fetched.PushNotificationConfig.Url);

                        ListTaskPushNotificationConfigResponse configs = await client.ListTaskPushNotificationConfigAsync(new ListTaskPushNotificationConfigRequest
                        {
                            TaskId = response.Task.Id
                        }, ct).ConfigureAwait(false);
                        TestAssert.Equal(1, configs.Configs.Count);

                        await client.DeleteTaskPushNotificationConfigAsync(new DeleteTaskPushNotificationConfigRequest
                        {
                            TaskId = response.Task.Id,
                            ConfigId = "grpc-webhook"
                        }, ct).ConfigureAwait(false);

                        AgentCard extended = await client.GetExtendedAgentCardAsync(new GetExtendedAgentCardRequest(), ct).ConfigureAwait(false);
                        TestAssert.Equal("Voltaic Extended Agent", extended.Name);
                        TestAssert.True(extended.SupportedInterfaces.Any(item => item.ProtocolBinding == "GRPC"), "Extended Agent Card should advertise gRPC.");
                    }),

                    Case(suiteId, "GrpcErrorMapsToA2AProtocolException", "A2A gRPC status trailers map protocol errors back to A2AProtocolException", async ct =>
                    {
                        await using A2AGrpcTestFixture fixture = await A2AGrpcTestFixture.StartAsync(ct).ConfigureAwait(false);
                        using A2AGrpcClient client = new A2AGrpcClient(fixture.BaseUrl, fixture.Client);

                        A2AProtocolException? ex = null;
                        try
                        {
                            await client.GetTaskAsync(new GetTaskRequest { Id = "missing-grpc-task" }, ct).ConfigureAwait(false);
                        }
                        catch (A2AProtocolException caught)
                        {
                            ex = caught;
                        }

                        TestAssert.NotNull(ex, "Missing gRPC task should map to an A2A protocol exception.");
                        TestAssert.Equal(A2AErrorCode.TaskNotFound, ex!.ErrorCode);
                    }),

                    Case(suiteId, "GrpcPreservesRichMessagePartsAndMetadata", "A2A gRPC preserves text, raw, URL, data parts, and metadata through task history", async ct =>
                    {
                        await using A2AGrpcTestFixture fixture = await A2AGrpcTestFixture.StartAsync(ct).ConfigureAwait(false);
                        using A2AGrpcClient client = new A2AGrpcClient(fixture.BaseUrl, fixture.Client);

                        SendMessageRequest request = CreateMessageRequest("rich");
                        request.Message.Parts.Add(Part.FromRaw(new byte[] { 1, 2, 3, 4 }, "application/octet-stream", "payload.bin"));
                        request.Message.Parts.Add(Part.FromUrl("https://example.com/payload.txt", "text/plain", "payload.txt"));
                        request.Message.Parts.Add(Part.FromData(ParseJsonValue("""{"kind":"example","count":2}""")));
                        request.Message.Metadata = new Dictionary<string, object?>
                        {
                            { "source", ParseJsonValue("\"qa\"") },
                            { "attempt", ParseJsonValue("7") }
                        };
                        request.Metadata = new Dictionary<string, object?>
                        {
                            { "requestId", ParseJsonValue("\"req-123\"") }
                        };

                        SendMessageResponse response = await client.SendMessageAsync(request, ct).ConfigureAwait(false);
                        TestAssert.NotNull(response.Task, "gRPC SendMessage should return a task.");

                        AgentTask task = await client.GetTaskAsync(new GetTaskRequest { Id = response.Task!.Id }, ct).ConfigureAwait(false);
                        Message userMessage = task.History!.Single(message => message.Role == Role.User);
                        TestAssert.Equal(4, userMessage.Parts.Count);
                        TestAssert.Equal("rich", userMessage.Parts[0].Text);
                        TestAssert.Equal("application/octet-stream", userMessage.Parts[1].MediaType);
                        TestAssert.Equal("payload.bin", userMessage.Parts[1].Filename);
                        TestAssert.Equal(4, userMessage.Parts[1].Raw!.Length);
                        TestAssert.Equal("https://example.com/payload.txt", userMessage.Parts[2].Url);
                        TestAssert.Equal("example", new RpcParameters(JsonSerializer.Serialize(userMessage.Parts[3].Data, A2AJson.DefaultOptions)).GetString("kind"));
                        TestAssert.Equal("qa", MetaValue<string>(userMessage.Metadata!["source"]));
                        TestAssert.Equal(7, MetaValue<int>(userMessage.Metadata["attempt"]));
                    }),

                    Case(suiteId, "GrpcSubscribeAndCancelTask", "A2A gRPC SubscribeToTask receives live cancellation updates", async ct =>
                    {
                        await using A2AGrpcTestFixture fixture = await A2AGrpcTestFixture.StartAsync(ct, new WorkingOnlyAgent()).ConfigureAwait(false);
                        using A2AGrpcClient client = new A2AGrpcClient(fixture.BaseUrl, fixture.Client);

                        SendMessageResponse response = await client.SendMessageAsync(CreateMessageRequest("subscribe"), ct).ConfigureAwait(false);
                        TestAssert.NotNull(response.Task, "Working agent should return a task.");
                        TestAssert.Equal(TaskState.Working, response.Task!.Status.State);

                        using CancellationTokenSource subscriptionTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        subscriptionTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                        IAsyncEnumerator<StreamResponse> enumerator = client.SubscribeToTaskAsync(
                            new SubscribeToTaskRequest { Id = response.Task.Id },
                            subscriptionTimeout.Token).GetAsyncEnumerator(subscriptionTimeout.Token);

                        try
                        {
                            TestAssert.True(await enumerator.MoveNextAsync().ConfigureAwait(false), "Subscription should yield the current task.");
                            TestAssert.Equal(response.Task.Id, enumerator.Current.Task!.Id);

                            AgentTask canceled = await client.CancelTaskAsync(new CancelTaskRequest { Id = response.Task.Id }, ct).ConfigureAwait(false);
                            TestAssert.Equal(TaskState.Canceled, canceled.Status.State);

                            TestAssert.True(await enumerator.MoveNextAsync().ConfigureAwait(false), "Subscription should yield cancellation update.");
                            TestAssert.Equal(TaskState.Canceled, enumerator.Current.StatusUpdate!.Status.State);
                        }
                        finally
                        {
                            await enumerator.DisposeAsync().ConfigureAwait(false);
                        }
                    }),

                    Case(suiteId, "GrpcAuthenticationBlocksRpcButAllowsAgentCard", "A2A gRPC authentication blocks RPCs while Agent Card discovery stays public", async ct =>
                    {
                        await using A2AGrpcTestFixture fixture = await A2AGrpcTestFixture.StartAsync(ct, blockRpcWithAuthentication: true).ConfigureAwait(false);
                        using HttpResponseMessage cardResponse = await fixture.Client.GetAsync($"{fixture.BaseUrl}{A2AProtocol.AgentCardPath}", ct).ConfigureAwait(false);
                        TestAssert.Equal(HttpStatusCode.OK, cardResponse.StatusCode);

                        using A2AGrpcClient client = new A2AGrpcClient(fixture.BaseUrl, fixture.Client);
                        HttpRequestException? ex = null;
                        try
                        {
                            await client.SendMessageAsync(CreateMessageRequest("blocked"), ct).ConfigureAwait(false);
                        }
                        catch (HttpRequestException caught)
                        {
                            ex = caught;
                        }

                        TestAssert.NotNull(ex, "Blocked gRPC RPC should surface an HTTP request failure.");
                        TestAssert.Equal(HttpStatusCode.Forbidden, ex!.StatusCode);
                    }),

                    Case(suiteId, "AuthenticatedCallerReachesAgentContext", "The authenticated caller (Principal + Claims) reaches the A2A agent handler context over HTTP", async ct =>
                    {
                        CapturingAuthAgent agent = new CapturingAuthAgent();
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct, agent, server =>
                            server.AuthenticationHandler = _ => Task.FromResult(new AuthenticationResult
                            {
                                IsAuthenticated = true,
                                Principal = "a2a-user",
                                Claims = new Dictionary<string, string> { { "tenantId", "tenant-7" } }
                            })).ConfigureAwait(false);
                        using A2AClient client = new A2AClient(fixture.EndpointUrl, fixture.Client);

                        SendMessageResponse response = await client.SendMessageAsync(CreateMessageRequest("hi"), ct).ConfigureAwait(false);

                        TestAssert.NotNull(response.Task, "SendMessage should return a task.");
                        TestAssert.True(agent.Invoked, "Agent handler should have run.");
                        TestAssert.False(agent.PrincipalWasNull, "Principal should be non-null for an authenticated request.");
                        TestAssert.Equal("a2a-user", agent.Principal, "Principal should match the AuthenticationResult.");
                        TestAssert.Equal("tenant-7", agent.TenantId, "tenantId claim should reach the agent context.");
                    }),

                    Case(suiteId, "UnauthenticatedRequestHasNullCallerInContext", "Without an AuthenticationHandler the A2A agent context carries no caller identity", async ct =>
                    {
                        CapturingAuthAgent agent = new CapturingAuthAgent();
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct, agent).ConfigureAwait(false);
                        using A2AClient client = new A2AClient(fixture.EndpointUrl, fixture.Client);

                        await client.SendMessageAsync(CreateMessageRequest("hi"), ct).ConfigureAwait(false);

                        TestAssert.True(agent.Invoked, "Agent handler should have run.");
                        TestAssert.True(agent.PrincipalWasNull, "Principal should be null when no AuthenticationHandler is configured.");
                        TestAssert.Null(agent.TenantId, "Claims should be absent when no AuthenticationHandler is configured.");
                    }),

                    Case(suiteId, "GrpcAuthenticatedCallerReachesAgentContext", "The authenticated caller reaches the agent context over the A2A gRPC transport", async ct =>
                    {
                        CapturingAuthAgent agent = new CapturingAuthAgent();
                        await using A2AGrpcTestFixture fixture = await A2AGrpcTestFixture.StartAsync(ct, agent, configure: server =>
                            server.AuthenticationHandler = _ => Task.FromResult(new AuthenticationResult
                            {
                                IsAuthenticated = true,
                                Principal = "grpc-user",
                                Claims = new Dictionary<string, string> { { "tenantId", "tenant-grpc" } }
                            })).ConfigureAwait(false);
                        using A2AGrpcClient client = new A2AGrpcClient(fixture.BaseUrl, fixture.Client);

                        SendMessageResponse response = await client.SendMessageAsync(CreateMessageRequest("hi"), ct).ConfigureAwait(false);

                        TestAssert.NotNull(response.Task, "gRPC SendMessage should return a task.");
                        TestAssert.True(agent.Invoked, "Agent handler should have run.");
                        TestAssert.Equal("grpc-user", agent.Principal, "Principal should reach the agent over gRPC.");
                        TestAssert.Equal("tenant-grpc", agent.TenantId, "tenantId claim should reach the agent over gRPC.");
                    }),

                    Case(suiteId, "ReturnImmediatelyPersistsSubmittedTask", "A2A returnImmediately returns a submitted task and lets the handler finish in the background", async ct =>
                    {
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct, new SlowAgent()).ConfigureAwait(false);
                        using A2AClient client = new A2AClient(fixture.EndpointUrl, fixture.Client);

                        SendMessageRequest request = CreateMessageRequest("return-immediately");
                        request.Configuration = new SendMessageConfiguration { ReturnImmediately = true };
                        SendMessageResponse response = await client.SendMessageAsync(request, ct).ConfigureAwait(false);

                        TestAssert.NotNull(response.Task, "returnImmediately should return a task.");
                        TestAssert.Equal(TaskState.Submitted, response.Task!.Status.State);

                        AgentTask completed = await WaitForTaskStateAsync(client, response.Task.Id, TaskState.Completed, ct).ConfigureAwait(false);
                        TestAssert.True(completed.History?.Any(message => message.Role == Role.Agent) == true, "Background handler should append the agent response.");
                    }),

                    Case(suiteId, "OfficialJsonRpcRequestShapeAccepted", "Voltaic server accepts official SDK style A2A JSON-RPC request payloads", async ct =>
                    {
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct).ConfigureAwait(false);
                        string body = """{"jsonrpc":"2.0","method":"SendMessage","id":1,"params":{"message":{"messageId":"m-official","role":"ROLE_USER","parts":[{"text":"official"}]}}}""";
                        using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, fixture.EndpointUrl);
                        request.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, A2AProtocol.ProtocolVersion);
                        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

                        using HttpResponseMessage response = await fixture.Client.SendAsync(request, ct).ConfigureAwait(false);
                        string responseBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        TestAssert.Equal(HttpStatusCode.OK, response.StatusCode);

                        JsonRpcResponse? rpc = JsonSerializer.Deserialize<JsonRpcResponse>(responseBody, A2AJson.DefaultOptions);
                        TestAssert.NotNull(rpc?.Result, "JSON-RPC response should contain result.");
                        string resultJson = JsonSerializer.Serialize(rpc!.Result, A2AJson.DefaultOptions);
                        SendMessageResponse? sendResponse = JsonSerializer.Deserialize<SendMessageResponse>(resultJson, A2AJson.DefaultOptions);
                        TestAssert.Equal(TaskState.Completed, sendResponse!.Task!.Status.State);
                    }),

                    Case(suiteId, "OfficialRestPushConfigBodyAccepted", "Voltaic server accepts official SDK HTTP+JSON push config request bodies", async ct =>
                    {
                        await using A2ATestFixture fixture = await A2ATestFixture.StartAsync(ct).ConfigureAwait(false);
                        using A2AClient rpcClient = new A2AClient(fixture.EndpointUrl, fixture.Client);
                        string taskId = (await rpcClient.SendMessageAsync(CreateMessageRequest("official-rest"), ct).ConfigureAwait(false)).Task!.Id;
                        PushNotificationConfig config = new PushNotificationConfig
                        {
                            Id = "official-rest",
                            Url = "https://example.com/official"
                        };
                        string json = JsonSerializer.Serialize(config, A2AJson.DefaultOptions);

                        using HttpResponseMessage response = await fixture.Client.PostAsync(
                            $"{fixture.BaseUrl}/tasks/{taskId}/pushNotificationConfigs",
                            new StringContent(json, Encoding.UTF8, "application/json"),
                            ct).ConfigureAwait(false);

                        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        TestAssert.Equal(HttpStatusCode.OK, response.StatusCode);
                        TaskPushNotificationConfig? created = JsonSerializer.Deserialize<TaskPushNotificationConfig>(body, A2AJson.DefaultOptions);
                        TestAssert.Equal("official-rest", created!.Id);
                        TestAssert.Equal("https://example.com/official", created.PushNotificationConfig.Url);
                    }),
                });
        }
    }
}
