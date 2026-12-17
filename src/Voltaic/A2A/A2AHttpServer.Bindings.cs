namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    public sealed partial class A2AHttpServer
    {
        // Runs the agent handler for one task as the agent stage: span "a2a.agent execute" and voltaic.a2a.agent.duration.
        private static async Task ExecuteAgentAsync(IA2AAgentHandler handler, A2ARequestContext context, A2AAgentEventQueue queue, string mode, CancellationToken token)
        {
            TagList tags = new TagList { { VoltaicTelemetryNames.AttrKind, mode } };
            using VoltaicOperation? operation = VoltaicOperation.Start(VoltaicInstruments.A2AAgentDuration, null, VoltaicTelemetryNames.SpanA2AAgentExecute, ActivityKind.Internal, tags);
            operation?.SetSpanTag(VoltaicTelemetryNames.AttrA2ATaskId, context.TaskId);
            try
            {
                await handler.ExecuteAsync(context, queue, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                operation?.Fail(ex);
                throw;
            }
        }

        private async Task HandleJsonRpcAsync(HttpListenerContext context, CancellationToken token)
        {
            if (context.Request.HttpMethod != "POST")
            {
                await SendTextAsync(context, 405, "Method not allowed", token).ConfigureAwait(false);
                return;
            }

            string body;
            try
            {
                body = await ReadBodyAsync(context.Request).ConfigureAwait(false);
            }
            catch (MessageTooLargeException tooLarge)
            {
                LogMessage($"Rejected a request body larger than MaxRequestBodySize ({tooLarge.Limit} bytes)");
                VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolA2A, VoltaicTelemetryNames.TransportA2AJsonRpc, "too_large");
                context.Response.StatusCode = 413;
                await SendJsonAsync(context, BuildErrorResponse(new A2AProtocolException(A2AErrorCode.InvalidRequest, "Invalid Request: " + tooLarge.Message), null), token).ConfigureAwait(false);
                return;
            }

            JsonRpcRequest? request;
            try
            {
                request = VoltaicJsonSerializer.Deserialize<JsonRpcRequest>(body, A2AJson.DefaultOptions);
            }
            catch (JsonException)
            {
                VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolA2A, VoltaicTelemetryNames.TransportA2AJsonRpc, "parse_error");
                await SendJsonRpcErrorAsync(context, new A2AProtocolException(A2AErrorCode.ParseError, "Parse error"), null, token).ConfigureAwait(false);
                return;
            }

            if (request == null || String.IsNullOrWhiteSpace(request.Method))
            {
                await SendJsonRpcErrorAsync(context, new A2AProtocolException(A2AErrorCode.InvalidRequest, "Invalid JSON-RPC request."), request?.Id, token).ConfigureAwait(false);
                return;
            }

            A2AProtocolException? refused = A2AVersionCheck.Check(RequestedVersion(context.Request), RequireVersionHeader, VoltaicTelemetryNames.TransportA2AJsonRpc);
            if (refused == null && !A2AProtocol.IsValidMethod(request.Method))
            {
                VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolA2A, VoltaicTelemetryNames.TransportA2AJsonRpc, "method_not_found");
                await SendJsonRpcErrorAsync(context, new A2AProtocolException(A2AErrorCode.MethodNotFound, $"Method '{request.Method}' was not found."), request.Id, token).ConfigureAwait(false);
                return;
            }

            using VoltaicOperation? operation = StartBindingOperation(VoltaicTelemetryNames.TransportA2AJsonRpc, request.Method);

            if (A2AProtocol.IsStreamingMethod(request.Method))
            {
                context.Response.StatusCode = 200;
                context.Response.ContentType = "text/event-stream";
                context.Response.SendChunked = true;
                await context.Response.OutputStream.WriteAsync(_SsePrelude, 0, _SsePrelude.Length, token).ConfigureAwait(false);
                await context.Response.OutputStream.FlushAsync(token).ConfigureAwait(false);

                try
                {
                    if (refused != null) throw refused;
                    await foreach (StreamResponse item in InvokeStreamingMethodAsync(request.Method, request.Params, token).ConfigureAwait(false))
                    {
                        JsonRpcResponse response = new JsonRpcResponse { Id = request.Id, Result = item };
                        await SendSseJsonAsync(context.Response, response, token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    operation?.Fail(ex);
                    JsonRpcResponse response = BuildErrorResponse(ex, request.Id);
                    await SendSseJsonAsync(context.Response, response, token).ConfigureAwait(false);
                }
                finally
                {
                    context.Response.Close();
                }

                return;
            }

            try
            {
                if (refused != null) throw refused;
                object? result = await InvokeMethodAsync(request.Method, request.Params, token).ConfigureAwait(false);
                if (request.Method == A2AProtocol.GetExtendedAgentCard) context.Response.AddHeader("Cache-Control", A2ACardCaching.PrivateCacheControl);
                JsonRpcResponse response = new JsonRpcResponse { Id = request.Id, Result = result };
                await SendJsonAsync(context, response, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                operation?.Fail(ex);
                await SendJsonRpcErrorAsync(context, ex, request.Id, token).ConfigureAwait(false);
            }
        }

        private async Task<bool> TryHandleRestAsync(HttpListenerContext context, string path, CancellationToken token)
        {
            string[] segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);

            if (context.Request.HttpMethod == "POST" && path == "/message:send")
            {
                SendMessageRequest request = await ReadJsonAsync<SendMessageRequest>(context.Request).ConfigureAwait(false);
                await SendJsonAsync(context, await SendMessageAsync(request, false, token).ConfigureAwait(false), token).ConfigureAwait(false);
                return true;
            }

            if (context.Request.HttpMethod == "POST" && path == "/message:stream")
            {
                SendMessageRequest request = await ReadJsonAsync<SendMessageRequest>(context.Request).ConfigureAwait(false);
                await SendRestStreamAsync(context, SendStreamingMessageAsync(request, token), token).ConfigureAwait(false);
                return true;
            }

            if (segments.Length == 1 && segments[0] == "tasks" && context.Request.HttpMethod == "GET")
            {
                ListTasksRequest request = new ListTasksRequest
                {
                    ContextId = context.Request.QueryString["contextId"],
                    Status = TryParseTaskState(context.Request.QueryString["status"]),
                    PageToken = context.Request.QueryString["pageToken"],
                    PageSize = TryParseInt(context.Request.QueryString["pageSize"]),
                    HistoryLength = TryParseInt(context.Request.QueryString["historyLength"]),
                    StatusTimestampAfter = TryParseDateTimeOffset(context.Request.QueryString["statusTimestampAfter"]),
                    IncludeArtifacts = TryParseBool(context.Request.QueryString["includeArtifacts"])
                };
                await SendJsonAsync(context, await ListTasksAsync(request, token).ConfigureAwait(false), token).ConfigureAwait(false);
                return true;
            }

            if (segments.Length >= 2 && segments[0] == "tasks")
            {
                string taskId = Uri.UnescapeDataString(segments[1]);
                if (segments.Length == 2 && context.Request.HttpMethod == "GET" && !segments[1].EndsWith(":subscribe", StringComparison.Ordinal))
                {
                    GetTaskRequest request = new GetTaskRequest
                    {
                        Id = taskId,
                        HistoryLength = TryParseInt(context.Request.QueryString["historyLength"])
                    };
                    await SendJsonAsync(context, await GetTaskAsync(request, token).ConfigureAwait(false), token).ConfigureAwait(false);
                    return true;
                }

                if (segments.Length == 2 && segments[1].EndsWith(":cancel", StringComparison.Ordinal))
                {
                    string id = Uri.UnescapeDataString(segments[1].Substring(0, segments[1].Length - ":cancel".Length));
                    await SendJsonAsync(context, await CancelTaskAsync(new CancelTaskRequest { Id = id }, token).ConfigureAwait(false), token).ConfigureAwait(false);
                    return true;
                }

                if (segments.Length == 2 && segments[1].EndsWith(":subscribe", StringComparison.Ordinal))
                {
                    string id = Uri.UnescapeDataString(segments[1].Substring(0, segments[1].Length - ":subscribe".Length));
                    await SendRestStreamAsync(context, SubscribeToTaskAsync(new SubscribeToTaskRequest { Id = id }, token), token).ConfigureAwait(false);
                    return true;
                }

                if (segments.Length >= 3 && segments[2] == "pushNotificationConfigs")
                {
                    if (segments.Length == 3 && context.Request.HttpMethod == "POST")
                    {
                        CreateTaskPushNotificationConfigRequest request = await ReadPushNotificationConfigRequestAsync(context.Request).ConfigureAwait(false);
                        request.TaskId = taskId;
                        await SendJsonAsync(context, await CreateTaskPushNotificationConfigAsync(request, token).ConfigureAwait(false), token).ConfigureAwait(false);
                        return true;
                    }

                    if (segments.Length == 3 && context.Request.HttpMethod == "GET")
                    {
                        await SendJsonAsync(context, await ListTaskPushNotificationConfigAsync(new ListTaskPushNotificationConfigRequest { TaskId = taskId }, token).ConfigureAwait(false), token).ConfigureAwait(false);
                        return true;
                    }

                    if (segments.Length == 4)
                    {
                        string configId = Uri.UnescapeDataString(segments[3]);
                        if (context.Request.HttpMethod == "GET")
                        {
                            await SendJsonAsync(context, await GetTaskPushNotificationConfigAsync(new GetTaskPushNotificationConfigRequest { TaskId = taskId, ConfigId = configId }, token).ConfigureAwait(false), token).ConfigureAwait(false);
                            return true;
                        }

                        if (context.Request.HttpMethod == "DELETE")
                        {
                            await DeleteTaskPushNotificationConfigAsync(new DeleteTaskPushNotificationConfigRequest { TaskId = taskId, ConfigId = configId }, token).ConfigureAwait(false);
                            await SendJsonAsync(context, JsonEmptyObject.Instance, token).ConfigureAwait(false);
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private async Task<object?> InvokeMethodAsync(string method, object? parameters, CancellationToken token)
        {
            return method switch
            {
                A2AProtocol.SendMessage => await SendMessageAsync(DeserializeParams<SendMessageRequest>(parameters), false, token).ConfigureAwait(false),
                A2AProtocol.GetTask => await GetTaskAsync(DeserializeParams<GetTaskRequest>(parameters), token).ConfigureAwait(false),
                A2AProtocol.ListTasks => await ListTasksAsync(DeserializeParams<ListTasksRequest>(parameters), token).ConfigureAwait(false),
                A2AProtocol.CancelTask => await CancelTaskAsync(DeserializeParams<CancelTaskRequest>(parameters), token).ConfigureAwait(false),
                A2AProtocol.CreateTaskPushNotificationConfig => await CreateTaskPushNotificationConfigAsync(DeserializeParams<CreateTaskPushNotificationConfigRequest>(parameters), token).ConfigureAwait(false),
                A2AProtocol.GetTaskPushNotificationConfig => await GetTaskPushNotificationConfigAsync(DeserializeParams<GetTaskPushNotificationConfigRequest>(parameters), token).ConfigureAwait(false),
                A2AProtocol.ListTaskPushNotificationConfig => await ListTaskPushNotificationConfigAsync(DeserializeParams<ListTaskPushNotificationConfigRequest>(parameters), token).ConfigureAwait(false),
                A2AProtocol.ListTaskPushNotificationConfigLegacy => await ListTaskPushNotificationConfigAsync(DeserializeParams<ListTaskPushNotificationConfigRequest>(parameters), token).ConfigureAwait(false),
                A2AProtocol.DeleteTaskPushNotificationConfig => await DeleteForRpcAsync(DeserializeParams<DeleteTaskPushNotificationConfigRequest>(parameters), token).ConfigureAwait(false),
                A2AProtocol.GetExtendedAgentCard => GetExtendedAgentCard(),
                _ => throw new A2AProtocolException(A2AErrorCode.MethodNotFound, $"Method '{method}' was not found.")
            };
        }

        private async IAsyncEnumerable<StreamResponse> InvokeStreamingMethodAsync(string method, object? parameters, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            if (method == A2AProtocol.SendStreamingMessage)
            {
                await foreach (StreamResponse item in SendStreamingMessageAsync(DeserializeParams<SendMessageRequest>(parameters), token).ConfigureAwait(false))
                {
                    yield return item;
                }
                yield break;
            }

            if (method == A2AProtocol.SubscribeToTask)
            {
                await foreach (StreamResponse item in SubscribeToTaskAsync(DeserializeParams<SubscribeToTaskRequest>(parameters), token).ConfigureAwait(false))
                {
                    yield return item;
                }
                yield break;
            }

            throw new A2AProtocolException(A2AErrorCode.MethodNotFound, $"Method '{method}' was not found.");
        }
    }
}
