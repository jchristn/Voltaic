namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.A2A;

    /// <summary>
    /// The Voltaic client of one binding, for one user and tenant.
    /// </summary>
    internal sealed class A2ATestCaller : IDisposable
    {
        private readonly A2AClient? _JsonRpc;
        private readonly A2AHttpJsonClient? _Rest;
        private readonly A2AGrpcClient? _Grpc;
        private readonly string? _Tenant;

        public A2ATestCaller(string binding, string baseUrl, HttpClient http, string? tenant)
        {
            Http = http;
            BaseUrl = baseUrl;
            _Tenant = tenant;
            if (binding == "jsonrpc") _JsonRpc = new A2AClient(baseUrl + "/a2a", http);
            else if (binding == "rest") _Rest = new A2AHttpJsonClient(baseUrl, http);
            else _Grpc = new A2AGrpcClient(baseUrl, http);
        }

        public HttpClient Http { get; }

        public string BaseUrl { get; }

        public Task<SendMessageResponse> SendAsync(SendMessageRequest request, CancellationToken token)
        {
            request.Tenant = _Tenant;
            return _JsonRpc?.SendMessageAsync(request, token) ?? _Rest?.SendMessageAsync(request, token) ?? _Grpc!.SendMessageAsync(request, token);
        }

        public async Task<List<StreamResponse>> StreamAsync(SendMessageRequest request, CancellationToken token)
        {
            request.Tenant = _Tenant;
            return await ReadAsync(_JsonRpc?.SendStreamingMessageAsync(request, token) ?? _Rest?.SendStreamingMessageAsync(request, token) ?? _Grpc!.SendStreamingMessageAsync(request, token)).ConfigureAwait(false);
        }

        public IAsyncEnumerable<StreamResponse> Subscribe(string taskId, CancellationToken token)
        {
            SubscribeToTaskRequest request = new SubscribeToTaskRequest { Id = taskId, Tenant = _Tenant };
            return _JsonRpc?.SubscribeToTaskAsync(request, token) ?? _Rest?.SubscribeToTaskAsync(request, token) ?? _Grpc!.SubscribeToTaskAsync(request, token);
        }

        public Task<List<StreamResponse>> SubscribeAsync(string taskId, CancellationToken token) => ReadAsync(Subscribe(taskId, token));

        public Task<AgentTask> GetAsync(string taskId, CancellationToken token)
        {
            GetTaskRequest request = new GetTaskRequest { Id = taskId, Tenant = _Tenant };
            return _JsonRpc?.GetTaskAsync(request, token) ?? _Rest?.GetTaskAsync(request, token) ?? _Grpc!.GetTaskAsync(request, token);
        }

        public Task<ListTasksResponse> ListAsync(CancellationToken token, int? pageSize = null)
        {
            ListTasksRequest request = new ListTasksRequest { Tenant = _Tenant, PageSize = pageSize };
            return _JsonRpc?.ListTasksAsync(request, token) ?? _Rest?.ListTasksAsync(request, token) ?? _Grpc!.ListTasksAsync(request, token);
        }

        public Task<AgentTask> CancelAsync(string taskId, CancellationToken token)
        {
            CancelTaskRequest request = new CancelTaskRequest { Id = taskId, Tenant = _Tenant };
            return _JsonRpc?.CancelTaskAsync(request, token) ?? _Rest?.CancelTaskAsync(request, token) ?? _Grpc!.CancelTaskAsync(request, token);
        }

        public Task<TaskPushNotificationConfig> CreatePushAsync(string taskId, string url, CancellationToken token)
        {
            CreateTaskPushNotificationConfigRequest request = new CreateTaskPushNotificationConfigRequest { TaskId = taskId, ConfigId = "c1", Tenant = _Tenant, Config = new PushNotificationConfig { Id = "c1", Url = url } };
            return _JsonRpc?.CreateTaskPushNotificationConfigAsync(request, token) ?? _Rest?.CreateTaskPushNotificationConfigAsync(request, token) ?? _Grpc!.CreateTaskPushNotificationConfigAsync(request, token);
        }

        public Task<TaskPushNotificationConfig> GetPushAsync(string taskId, CancellationToken token)
        {
            GetTaskPushNotificationConfigRequest request = new GetTaskPushNotificationConfigRequest { TaskId = taskId, ConfigId = "c1", Tenant = _Tenant };
            return _JsonRpc?.GetTaskPushNotificationConfigAsync(request, token) ?? _Rest?.GetTaskPushNotificationConfigAsync(request, token) ?? _Grpc!.GetTaskPushNotificationConfigAsync(request, token);
        }

        public Task<ListTaskPushNotificationConfigResponse> ListPushAsync(string taskId, CancellationToken token)
        {
            ListTaskPushNotificationConfigRequest request = new ListTaskPushNotificationConfigRequest { TaskId = taskId, Tenant = _Tenant };
            return _JsonRpc?.ListTaskPushNotificationConfigAsync(request, token) ?? _Rest?.ListTaskPushNotificationConfigAsync(request, token) ?? _Grpc!.ListTaskPushNotificationConfigAsync(request, token);
        }

        public Task DeletePushAsync(string taskId, CancellationToken token)
        {
            DeleteTaskPushNotificationConfigRequest request = new DeleteTaskPushNotificationConfigRequest { TaskId = taskId, ConfigId = "c1", Tenant = _Tenant };
            return _JsonRpc?.DeleteTaskPushNotificationConfigAsync(request, token) ?? _Rest?.DeleteTaskPushNotificationConfigAsync(request, token) ?? _Grpc!.DeleteTaskPushNotificationConfigAsync(request, token);
        }

        public Task<AgentCard> GetExtendedCardAsync(CancellationToken token)
        {
            GetExtendedAgentCardRequest request = new GetExtendedAgentCardRequest { Tenant = _Tenant };
            return _JsonRpc?.GetExtendedAgentCardAsync(request, token) ?? _Rest?.GetExtendedAgentCardAsync(request, token) ?? _Grpc!.GetExtendedAgentCardAsync(request, token);
        }

        public void Dispose()
        {
            _JsonRpc?.Dispose();
            _Rest?.Dispose();
            _Grpc?.Dispose();
            Http.Dispose();
        }

        private static async Task<List<StreamResponse>> ReadAsync(IAsyncEnumerable<StreamResponse> source)
        {
            List<StreamResponse> items = new List<StreamResponse>();
            await foreach (StreamResponse item in source.ConfigureAwait(false)) items.Add(item);
            return items;
        }
    }
}
