namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    public sealed partial class A2AEndpoint
    {
        // How long an HTTP+JSON stream waits for its first event before its headers are sent. Errors normally arrive well
        // within it and get a real status; an agent that stays silent longer must not look like a dead server.
        private static readonly TimeSpan _FirstEventWait = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Handles one HTTP request: an Agent Card, the JSON-RPC binding at <see cref="RpcPath"/>, or an HTTP+JSON route. Errors
        /// become responses, so it throws only when the request itself is unusable or canceled.
        /// </summary>
        /// <param name="request">The request. Must not be null.</param>
        /// <param name="token">Cancellation token that signals that the client disconnected. A streaming send and a send with <c>returnImmediately</c> keep running after it; other handlers are canceled.</param>
        /// <returns>The response. The host must write it and dispose it.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="request"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when <see cref="A2AEndpointRequest.Caller"/> is a failed authentication.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the endpoint is disposed.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is canceled.</exception>
        public async Task<A2AEndpointResponse> HandleAsync(A2AEndpointRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.Caller != null && !request.Caller.IsAuthenticated) throw new ArgumentException("A request whose authentication failed must be refused by the host.", nameof(request));
            if (Volatile.Read(ref _IsDisposed) != 0) throw new ObjectDisposedException(nameof(A2AEndpoint));
            token.ThrowIfCancellationRequested();

            string path = SplitAgentPath(request.Path, out string? pathAgent);
            string agentId = pathAgent ?? request.AgentId;
            Dictionary<string, string> query = ParseQuery(request.Query);

            if (request.Method == "GET" && IsCardPath(path)) return await HandleCardAsync(request, agentId, query, token).ConfigureAwait(false);
            if (StringComparer.OrdinalIgnoreCase.Equals(path, _RpcPath)) return await HandleJsonRpcAsync(request, agentId, query, token).ConfigureAwait(false);

            A2ARestRoute route = A2ARestRoute.Parse(request.Method, path);
            return route.Method == null ? NotFound() : await HandleRestAsync(request, route, agentId, query, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The route template of a request for telemetry, never the raw path, which carries task IDs.
        /// </summary>
        internal string RouteOf(string method, string path)
        {
            string inner = SplitAgentPath(path, out string? agent);
            string prefix = agent == null ? String.Empty : _AgentsPath + "/{agent}";
            if (IsCardPath(inner)) return prefix + A2AProtocol.AgentCardPath;
            if (StringComparer.OrdinalIgnoreCase.Equals(inner, _RpcPath)) return prefix + _RpcPath;
            A2ARestRoute route = A2ARestRoute.Parse(method, inner);
            return route.Method == null ? route.Template : prefix + route.Template;
        }

        private async Task<A2AEndpointResponse> HandleCardAsync(A2AEndpointRequest request, string agentId, Dictionary<string, string> query, CancellationToken token)
        {
            A2AAgent agent;
            try
            {
                agent = (await ResolveAgentAsync(CreateContext(request, agentId, SingleValue(query, "tenant"), "http+json"), null, token).ConfigureAwait(false)).Agent;
            }
            catch (A2AAgentNotFoundException)
            {
                return NotFound();
            }
            catch (Exception ex) when (!IsCanceled(ex, token))
            {
                return RestError(ex);
            }

            byte[] body = Encode(agent.Card);
            string etag = A2ACardCaching.ETag(body);
            bool unchanged = A2ACardCaching.Matches(request.Headers.TryGetValue("If-None-Match", out string? known) ? known : null, etag);
            A2AEndpointResponse response = unchanged ? new A2AEndpointResponse(304, null, Array.Empty<byte>()) : new A2AEndpointResponse(200, "application/json", body);
            response.Headers["ETag"] = etag;
            response.Headers["Cache-Control"] = A2ACardCaching.CacheControl(_AgentCardMaxAge);
            return response;
        }

        private async Task<A2AEndpointResponse> HandleJsonRpcAsync(A2AEndpointRequest request, string agentId, Dictionary<string, string> query, CancellationToken token)
        {
            if (request.Method != "POST") return Text(405, "Method not allowed");

            string body;
            try
            {
                body = await ReadBodyAsync(request, token).ConfigureAwait(false);
            }
            catch (MessageTooLargeException tooLarge)
            {
                LogMessage($"Rejected a request body larger than MaxRequestBodySize ({tooLarge.Limit} bytes)");
                VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolA2A, VoltaicTelemetryNames.TransportA2AJsonRpc, "too_large");
                return Json(413, BuildErrorResponse(new A2AProtocolException(A2AErrorCode.InvalidRequest, "Invalid Request: " + tooLarge.Message), null));
            }

            JsonRpcRequest? rpc;
            try
            {
                rpc = VoltaicJsonSerializer.Deserialize<JsonRpcRequest>(body, A2AJson.DefaultOptions);
            }
            catch (JsonException)
            {
                VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolA2A, VoltaicTelemetryNames.TransportA2AJsonRpc, "parse_error");
                return Json(200, BuildErrorResponse(new A2AProtocolException(A2AErrorCode.ParseError, "Parse error"), null));
            }

            if (rpc == null || String.IsNullOrWhiteSpace(rpc.Method))
            {
                return Json(200, BuildErrorResponse(new A2AProtocolException(A2AErrorCode.InvalidRequest, "Invalid JSON-RPC request."), rpc?.Id));
            }

            A2AProtocolException? refused = A2AVersionCheck.Check(RequestedVersion(request, query), RequireVersionHeader, VoltaicTelemetryNames.TransportA2AJsonRpc);
            if (refused == null && !A2AProtocol.IsValidMethod(rpc.Method))
            {
                VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolA2A, VoltaicTelemetryNames.TransportA2AJsonRpc, "method_not_found");
                return Json(200, BuildErrorResponse(new A2AProtocolException(A2AErrorCode.MethodNotFound, $"Method '{rpc.Method}' was not found."), rpc.Id));
            }

            // A stream keeps the operation open until the response is disposed.
            VoltaicOperation? operation = StartBindingOperation(VoltaicTelemetryNames.TransportA2AJsonRpc, rpc.Method);
            bool isOwned = false;
            bool streaming = A2AProtocol.IsStreamingMethod(rpc.Method);
            Func<Exception, object> onError = ex => BuildErrorResponse(ex, rpc.Id);
            try
            {
                if (refused != null) throw refused;
                string tenant = TenantOf(rpc.Params);
                A2AAgentCall call = await ResolveAgentAsync(CreateContext(request, agentId, tenant, "jsonrpc"), null, token).ConfigureAwait(false);
                if (streaming)
                {
                    A2AEventStream stream = new A2AEventStream(
                        InvokeStreaming(call, rpc.Method, rpc.Params, token),
                        item => new JsonRpcResponse { Id = rpc.Id, Result = item },
                        onError,
                        LogStreamError,
                        operation,
                        token);
                    isOwned = true;
                    return new A2AEndpointResponse(stream);
                }

                object? result = await InvokeMethodAsync(call, rpc.Method, rpc.Params, token).ConfigureAwait(false);
                A2AEndpointResponse response = Json(200, new JsonRpcResponse { Id = rpc.Id, Result = result });
                if (rpc.Method == A2AProtocol.GetExtendedAgentCard) response.Headers["Cache-Control"] = A2ACardCaching.PrivateCacheControl;
                return response;
            }
            catch (A2AAgentNotFoundException ex)
            {
                operation?.Fail(ex);
                return NotFound();
            }
            catch (Exception ex) when (!IsCanceled(ex, token))
            {
                if (streaming)
                {
                    isOwned = true;
                    return new A2AEndpointResponse(new A2AEventStream(ex, onError, LogStreamError, operation));
                }

                operation?.Fail(ex);
                return Json(200, onError(ex));
            }
            finally
            {
                if (!isOwned) operation?.Dispose();
            }
        }

        private async Task<A2AEndpointResponse> HandleRestAsync(A2AEndpointRequest request, A2ARestRoute route, string agentId, Dictionary<string, string> query, CancellationToken token)
        {
            VoltaicOperation? operation = StartBindingOperation(VoltaicTelemetryNames.TransportA2AHttpJson, route.Method);
            bool isOwned = false;
            try
            {
                A2AProtocolException? refused = A2AVersionCheck.Check(RequestedVersion(request, query), RequireVersionHeader, VoltaicTelemetryNames.TransportA2AHttpJson);
                if (refused != null) throw refused;

                string? method = AllowedMethod(route.Method!, request.Method);
                if (method == null) return NotFound();

                SendMessageRequest? send = null;
                CreateTaskPushNotificationConfigRequest? create = null;
                CancelTaskRequest? cancel = null;
                string? bodyTenant = null;
                if (method == A2AProtocol.SendMessage || method == A2AProtocol.SendStreamingMessage)
                {
                    send = await ReadJsonAsync<SendMessageRequest>(request, token).ConfigureAwait(false);
                    bodyTenant = send.Tenant;
                }
                else if (method == A2AProtocol.CreateTaskPushNotificationConfig)
                {
                    create = await ReadPushNotificationConfigRequestAsync(request, token).ConfigureAwait(false);
                    create.TaskId = route.TaskId;
                    bodyTenant = create.Tenant;
                }
                else if (method == A2AProtocol.CancelTask)
                {
                    cancel = await ReadJsonAsync<CancelTaskRequest>(request, token).ConfigureAwait(false);
                    cancel.Id = route.TaskId;
                    bodyTenant = cancel.Tenant;
                }

                string tenant = AgreeOnTenant(route.Tenant, bodyTenant, SingleValue(query, "tenant"));
                A2AAgentCall call = await ResolveAgentAsync(CreateContext(request, agentId, tenant, "http+json"), null, token).ConfigureAwait(false);

                if (method == A2AProtocol.SendStreamingMessage || method == A2AProtocol.SubscribeToTask)
                {
                    IAsyncEnumerable<StreamResponse> source = send != null
                        ? SendStreamingCoreAsync(call, send, token)
                        : SubscribeCoreAsync(call, new SubscribeToTaskRequest { Id = route.TaskId }, token);
                    A2AEventStream stream = new A2AEventStream(source, item => item, null, LogStreamError, operation, token);
                    isOwned = true;
                    try
                    {
                        await stream.WaitForFirstAsync(_FirstEventWait, token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        operation?.Fail(ex);
                        await stream.DisposeAsync().ConfigureAwait(false);
                        throw;
                    }

                    return new A2AEndpointResponse(stream);
                }

                A2AEndpointResponse response = Json(200, await InvokeRestAsync(call, method, route, query, send, create, cancel, token).ConfigureAwait(false));
                if (method == A2AProtocol.GetExtendedAgentCard) response.Headers["Cache-Control"] = A2ACardCaching.PrivateCacheControl;
                return response;
            }
            catch (A2AAgentNotFoundException ex)
            {
                operation?.Fail(ex);
                return NotFound();
            }
            catch (Exception ex) when (!IsCanceled(ex, token))
            {
                operation?.Fail(ex);
                return RestError(ex);
            }
            finally
            {
                if (!isOwned) operation?.Dispose();
            }
        }

        // The method a route serves for an HTTP verb, or null. Subscribe accepts any verb and cancel any but GET, which must not
        // change anything.
        private static string? AllowedMethod(string method, string verb)
        {
            switch (method)
            {
                case A2AProtocol.SendMessage:
                case A2AProtocol.SendStreamingMessage:
                case A2AProtocol.CreateTaskPushNotificationConfig:
                    return verb == "POST" ? method : null;
                case A2AProtocol.ListTasks:
                case A2AProtocol.GetTask:
                case A2AProtocol.GetExtendedAgentCard:
                case A2AProtocol.ListTaskPushNotificationConfig:
                case A2AProtocol.GetTaskPushNotificationConfig:
                    return verb == "GET" ? method : null;
                case A2AProtocol.CancelTask:
                    return verb == "GET" ? null : method;
                default:
                    return method;
            }
        }

        private async Task<object> InvokeRestAsync(A2AAgentCall call, string method, A2ARestRoute route, Dictionary<string, string> query, SendMessageRequest? send, CreateTaskPushNotificationConfigRequest? create, CancelTaskRequest? cancel, CancellationToken token)
        {
            switch (method)
            {
                case A2AProtocol.SendMessage:
                    return await SendCoreAsync(call, send!, false, token).ConfigureAwait(false);
                case A2AProtocol.ListTasks:
                    return await ListTasksCoreAsync(call, ListRequestOf(query), token).ConfigureAwait(false);
                case A2AProtocol.GetTask:
                    return await GetTaskCoreAsync(call, new GetTaskRequest { Id = route.TaskId, HistoryLength = ParseInt(SingleValue(query, "historyLength")) }, token).ConfigureAwait(false);
                case A2AProtocol.CancelTask:
                    return await CancelTaskCoreAsync(call, cancel!, token).ConfigureAwait(false);
                case A2AProtocol.CreateTaskPushNotificationConfig:
                    return await CreatePushConfigCoreAsync(call, create!, token).ConfigureAwait(false);
                case A2AProtocol.ListTaskPushNotificationConfig:
                    return await ListPushConfigsCoreAsync(call, new ListTaskPushNotificationConfigRequest { TaskId = route.TaskId }, token).ConfigureAwait(false);
                case A2AProtocol.GetTaskPushNotificationConfig:
                    return await GetPushConfigCoreAsync(call, new GetTaskPushNotificationConfigRequest { TaskId = route.TaskId, ConfigId = route.ConfigId }, token).ConfigureAwait(false);
                case A2AProtocol.DeleteTaskPushNotificationConfig:
                    await DeletePushConfigCoreAsync(call, new DeleteTaskPushNotificationConfigRequest { TaskId = route.TaskId, ConfigId = route.ConfigId }, token).ConfigureAwait(false);
                    return JsonEmptyObject.Instance;
                default:
                    return ExtendedCardOf(call);
            }
        }

        private async Task<object?> InvokeMethodAsync(A2AAgentCall call, string method, object? parameters, CancellationToken token)
        {
            switch (method)
            {
                case A2AProtocol.SendMessage:
                    return await SendCoreAsync(call, DeserializeParams<SendMessageRequest>(parameters), false, token).ConfigureAwait(false);
                case A2AProtocol.GetTask:
                    return await GetTaskCoreAsync(call, DeserializeParams<GetTaskRequest>(parameters), token).ConfigureAwait(false);
                case A2AProtocol.ListTasks:
                    return await ListTasksCoreAsync(call, DeserializeParams<ListTasksRequest>(parameters), token).ConfigureAwait(false);
                case A2AProtocol.CancelTask:
                    return await CancelTaskCoreAsync(call, DeserializeParams<CancelTaskRequest>(parameters), token).ConfigureAwait(false);
                case A2AProtocol.CreateTaskPushNotificationConfig:
                    return await CreatePushConfigCoreAsync(call, DeserializeParams<CreateTaskPushNotificationConfigRequest>(parameters), token).ConfigureAwait(false);
                case A2AProtocol.GetTaskPushNotificationConfig:
                    return await GetPushConfigCoreAsync(call, DeserializeParams<GetTaskPushNotificationConfigRequest>(parameters), token).ConfigureAwait(false);
                case A2AProtocol.ListTaskPushNotificationConfig:
                case A2AProtocol.ListTaskPushNotificationConfigLegacy:
                    return await ListPushConfigsCoreAsync(call, DeserializeParams<ListTaskPushNotificationConfigRequest>(parameters), token).ConfigureAwait(false);
                case A2AProtocol.DeleteTaskPushNotificationConfig:
                    await DeletePushConfigCoreAsync(call, DeserializeParams<DeleteTaskPushNotificationConfigRequest>(parameters), token).ConfigureAwait(false);
                    return JsonEmptyObject.Instance;
                case A2AProtocol.GetExtendedAgentCard:
                    return ExtendedCardOf(call);
                default:
                    throw new A2AProtocolException(A2AErrorCode.MethodNotFound, $"Method '{method}' was not found.");
            }
        }

        private IAsyncEnumerable<StreamResponse> InvokeStreaming(A2AAgentCall call, string method, object? parameters, CancellationToken token)
        {
            return method == A2AProtocol.SendStreamingMessage
                ? SendStreamingCoreAsync(call, DeserializeParams<SendMessageRequest>(parameters), token)
                : SubscribeCoreAsync(call, DeserializeParams<SubscribeToTaskRequest>(parameters), token);
        }

        private static ListTasksRequest ListRequestOf(Dictionary<string, string> query)
        {
            return new ListTasksRequest
            {
                ContextId = SingleValue(query, "contextId"),
                Status = ParseTaskState(SingleValue(query, "status")),
                PageToken = SingleValue(query, "pageToken"),
                PageSize = ParseInt(SingleValue(query, "pageSize")),
                HistoryLength = ParseInt(SingleValue(query, "historyLength")),
                StatusTimestampAfter = DateTimeOffset.TryParse(SingleValue(query, "statusTimestampAfter"), out DateTimeOffset after) ? after : null,
                IncludeArtifacts = Boolean.TryParse(SingleValue(query, "includeArtifacts"), out bool include) ? include : null
            };
        }

        private static A2ACallContext CreateContext(A2AEndpointRequest request, string agentId, string? tenant, string binding)
        {
            return new A2ACallContext
            {
                Caller = request.Caller,
                AgentId = agentId,
                Tenant = tenant ?? String.Empty,
                Binding = binding,
                Headers = request.Headers
            };
        }

        private static string TenantOf(object? parameters)
        {
            return parameters is JsonElement element
                && element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty("tenant", out JsonElement tenant)
                && tenant.ValueKind == JsonValueKind.String
                    ? tenant.GetString() ?? String.Empty
                    : String.Empty;
        }

        private static string AgreeOnTenant(params string?[] values)
        {
            string tenant = String.Empty;
            foreach (string? value in values)
            {
                if (String.IsNullOrEmpty(value)) continue;
                if (tenant.Length > 0 && !StringComparer.Ordinal.Equals(tenant, value)) throw A2AProtocolException.InvalidParams("The request names two different tenants.");
                tenant = value;
            }

            return tenant;
        }

        private string SplitAgentPath(string path, out string? agentId)
        {
            agentId = null;
            string? root = _AgentsPath;
            if (root == null || path.Length <= root.Length + 1 || path[root.Length] != '/' || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return path;

            int start = root.Length + 1;
            int end = path.IndexOf('/', start);
            string id = end < 0 ? path.Substring(start) : path.Substring(start, end - start);
            if (id.Length == 0) return path;
            agentId = Uri.UnescapeDataString(id);
            return end < 0 ? "/" : path.Substring(end);
        }

        private static bool IsCardPath(string path)
        {
            return StringComparer.OrdinalIgnoreCase.Equals(path, A2AProtocol.AgentCardPath);
        }

        private static bool IsCanceled(Exception ex, CancellationToken token)
        {
            return ex is OperationCanceledException && token.IsCancellationRequested;
        }

        // Parameters that cannot be read are the caller's mistake, not an internal error.
        private static T? Parse<T>(string json)
        {
            try
            {
                return VoltaicJsonSerializer.Deserialize<T>(json, A2AJson.DefaultOptions);
            }
            catch (JsonException ex)
            {
                throw A2AProtocolException.InvalidParams("The request parameters are not valid: " + ex.Message);
            }
        }

        private static T DeserializeParams<T>(object? parameters) where T : new()
        {
            if (parameters == null) return new T();
            string json = VoltaicJsonSerializer.Serialize(parameters, A2AJson.DefaultOptions);
            return Parse<T>(json) ?? new T();
        }

        private async Task<T> ReadJsonAsync<T>(A2AEndpointRequest request, CancellationToken token) where T : new()
        {
            string body = await ReadBodyAsync(request, token).ConfigureAwait(false);
            return String.IsNullOrWhiteSpace(body) ? new T() : Parse<T>(body) ?? new T();
        }

        private async Task<CreateTaskPushNotificationConfigRequest> ReadPushNotificationConfigRequestAsync(A2AEndpointRequest request, CancellationToken token)
        {
            string body = await ReadBodyAsync(request, token).ConfigureAwait(false);
            if (String.IsNullOrWhiteSpace(body)) return new CreateTaskPushNotificationConfigRequest();

            Dictionary<string, object?>? fields = Parse<Dictionary<string, object?>>(body);
            if (fields != null && fields.ContainsKey("config"))
            {
                return Parse<CreateTaskPushNotificationConfigRequest>(body) ?? new CreateTaskPushNotificationConfigRequest();
            }

            PushNotificationConfig? config = Parse<PushNotificationConfig>(body);
            return new CreateTaskPushNotificationConfigRequest
            {
                Tenant = fields != null && fields.TryGetValue("tenant", out object? tenant) && tenant is JsonElement element && element.ValueKind == JsonValueKind.String ? element.GetString() : null,
                ConfigId = config?.Id ?? string.Empty,
                Config = config ?? new PushNotificationConfig()
            };
        }

        private async Task<string> ReadBodyAsync(A2AEndpointRequest request, CancellationToken token)
        {
            int limit = _MaxRequestBodySize;
            if (request.Headers.TryGetValue("Content-Length", out string? declared) && Int64.TryParse(declared, out long length) && length > limit) throw new MessageTooLargeException(limit);
            using MemoryStream body = new MemoryStream();
            byte[] chunk = new byte[16384];
            while (true)
            {
                int read = await request.Body.ReadAsync(chunk, 0, chunk.Length, token).ConfigureAwait(false);
                if (read == 0) break;
                if (body.Length + read > limit) throw new MessageTooLargeException(limit);
                body.Write(chunk, 0, read);
            }

            using StreamReader reader = new StreamReader(new MemoryStream(body.GetBuffer(), 0, (int)body.Length), EncodingOf(request));
            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }

        private static Encoding EncodingOf(A2AEndpointRequest request)
        {
            if (!request.Headers.TryGetValue("Content-Type", out string? type) || !MediaTypeHeaderValue.TryParse(type, out MediaTypeHeaderValue? parsed) || String.IsNullOrEmpty(parsed.CharSet)) return Encoding.UTF8;
            try
            {
                return Encoding.GetEncoding(parsed.CharSet.Trim('"'));
            }
            catch (ArgumentException)
            {
                return Encoding.UTF8;
            }
        }

        // The version a request asks for: the header, or else the query parameter of the same name. An empty header counts as
        // missing.
        private static string? RequestedVersion(A2AEndpointRequest request, Dictionary<string, string> query)
        {
            return request.Headers.TryGetValue(A2AProtocol.VersionHeader, out string? header) && !String.IsNullOrWhiteSpace(header) ? header : SingleValue(query, A2AProtocol.VersionHeader);
        }

        // Names are compared without case, as HttpListener does. The first of repeated parameters counts.
        private static Dictionary<string, string> ParseQuery(string query)
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = pair.IndexOf('=');
                string name = equals < 0 ? pair : pair.Substring(0, equals);
                string value = equals < 0 ? String.Empty : pair.Substring(equals + 1);
                values.TryAdd(Uri.UnescapeDataString(name.Replace('+', ' ')), Uri.UnescapeDataString(value.Replace('+', ' ')));
            }

            return values;
        }

        private static string? SingleValue(Dictionary<string, string> query, string name)
        {
            return query.TryGetValue(name, out string? value) ? value : null;
        }

        private static int? ParseInt(string? value)
        {
            return Int32.TryParse(value, out int parsed) ? parsed : null;
        }

        private static TaskState? ParseTaskState(string? value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            try
            {
                return VoltaicJsonSerializer.Deserialize<TaskState>($"\"{value}\"", A2AJson.DefaultOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // An error of the HTTP+JSON binding, with the status the specification maps it to and a google.rpc.Status body.
        internal A2AEndpointResponse RestError(Exception ex)
        {
            LogMessage($"A2A request error: {ex.Message}");
            if (ex is MessageTooLargeException)
            {
                VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolA2A, VoltaicTelemetryNames.TransportA2AHttpJson, "too_large");
                return Json(413, A2ARestErrors.TooLargeBody(ex.Message));
            }

            JsonRpcError error = BuildErrorResponse(ex, null).Error!;
            A2AErrorCode code = Enum.IsDefined(typeof(A2AErrorCode), error.Code) ? (A2AErrorCode)error.Code : A2AErrorCode.InternalError;
            return Json(A2ARestErrors.HttpStatus(code), A2ARestErrors.Body(code, error.Message, A2ARestErrors.Metadata(ex as A2AProtocolException)));
        }

        // Protocol errors carry their own message and data. Anything else is reported generically, so details from handlers and
        // stores never reach the caller; they are logged.
        private JsonRpcResponse BuildErrorResponse(Exception ex, object? id)
        {
            if (!(ex is IJsonRpcErrorProvider)) LogMessage($"A2A internal error: {ex}");
            JsonRpcError error = ex is IJsonRpcErrorProvider provider
                ? provider.ToJsonRpcError()
                : new JsonRpcError { Code = (int)A2AErrorCode.InternalError, Message = "Internal error" };
            return new JsonRpcResponse { Id = id, Error = error };
        }

        private void LogStreamError(Exception ex)
        {
            LogMessage($"A2A stream error: {ex.Message}");
        }

        private static byte[] Encode(object value)
        {
            return Encoding.UTF8.GetBytes(VoltaicJsonSerializer.Serialize(value, A2AJson.DefaultOptions));
        }

        private static A2AEndpointResponse Json(int statusCode, object value)
        {
            return new A2AEndpointResponse(statusCode, "application/json", Encode(value));
        }

        private static A2AEndpointResponse Text(int statusCode, string text)
        {
            return new A2AEndpointResponse(statusCode, "text/plain", Encoding.UTF8.GetBytes(text));
        }

        // The same answer for a path that is no route and for an agent that does not exist.
        private static A2AEndpointResponse NotFound()
        {
            return Text(404, "Not found");
        }
    }
}
