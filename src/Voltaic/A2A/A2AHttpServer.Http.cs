namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    public sealed partial class A2AHttpServer
    {
        private static T DeserializeParams<T>(object? parameters) where T : new()
        {
            if (parameters == null)
            {
                return new T();
            }

            string json = VoltaicJsonSerializer.Serialize(parameters, A2AJson.DefaultOptions);
            return VoltaicJsonSerializer.Deserialize<T>(json, A2AJson.DefaultOptions) ?? new T();
        }

        private async Task<T> ReadJsonAsync<T>(HttpListenerRequest request) where T : new()
        {
            string body = await ReadBodyAsync(request).ConfigureAwait(false);
            if (String.IsNullOrWhiteSpace(body))
            {
                return new T();
            }

            return VoltaicJsonSerializer.Deserialize<T>(body, A2AJson.DefaultOptions) ?? new T();
        }

        private async Task<CreateTaskPushNotificationConfigRequest> ReadPushNotificationConfigRequestAsync(HttpListenerRequest request)
        {
            string body = await ReadBodyAsync(request).ConfigureAwait(false);
            if (String.IsNullOrWhiteSpace(body))
            {
                return new CreateTaskPushNotificationConfigRequest();
            }

            Dictionary<string, object?>? fields = VoltaicJsonSerializer.Deserialize<Dictionary<string, object?>>(body, A2AJson.DefaultOptions);
            if (fields != null && fields.ContainsKey("config"))
            {
                return VoltaicJsonSerializer.Deserialize<CreateTaskPushNotificationConfigRequest>(body, A2AJson.DefaultOptions)
                    ?? new CreateTaskPushNotificationConfigRequest();
            }

            PushNotificationConfig? config = VoltaicJsonSerializer.Deserialize<PushNotificationConfig>(body, A2AJson.DefaultOptions);
            return new CreateTaskPushNotificationConfigRequest
            {
                ConfigId = config?.Id ?? string.Empty,
                Config = config ?? new PushNotificationConfig()
            };
        }

        private async Task<string> ReadBodyAsync(HttpListenerRequest request)
        {
            int limit = _MaxRequestBodySize;
            if (request.ContentLength64 > limit) throw new MessageTooLargeException(limit);
            using MemoryStream body = new MemoryStream();
            byte[] chunk = new byte[16384];
            while (true)
            {
                int read = await request.InputStream.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
                if (read == 0) break;
                if (body.Length + read > limit) throw new MessageTooLargeException(limit);
                body.Write(chunk, 0, read);
            }

            using StreamReader reader = new StreamReader(new MemoryStream(body.GetBuffer(), 0, (int)body.Length), request.ContentEncoding ?? Encoding.UTF8);
            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }

        // The version a request asks for: the header, or else the query parameter of the same name. An empty header counts
        // as missing.
        private static string? RequestedVersion(HttpListenerRequest request)
        {
            string? header = request.Headers[A2AProtocol.VersionHeader];
            return String.IsNullOrWhiteSpace(header) ? request.QueryString[A2AProtocol.VersionHeader] : header;
        }

        private async Task SendAgentCardAsync(HttpListenerContext context, CancellationToken token)
        {
            byte[] body = Encoding.UTF8.GetBytes(VoltaicJsonSerializer.Serialize(AgentCard, A2AJson.DefaultOptions));
            string etag = A2ACardCaching.ETag(body);
            context.Response.AddHeader("ETag", etag);
            context.Response.AddHeader("Cache-Control", A2ACardCaching.CacheControl(_AgentCardMaxAge));

            // With CORS on, the headers depend on the Origin, so a cache may not reuse a response that had none for a
            // browser that sends one. ApplyCorsHeaders says so only when there is an Origin.
            if (EnableCors && String.IsNullOrEmpty(context.Response.Headers["Vary"])) context.Response.AddHeader("Vary", "Origin");

            if (A2ACardCaching.Matches(context.Request.Headers["If-None-Match"], etag))
            {
                context.Response.StatusCode = 304;
                context.Response.Close();
                return;
            }

            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = body.Length;
            await context.Response.OutputStream.WriteAsync(body, 0, body.Length, token).ConfigureAwait(false);
            context.Response.Close();
        }

        // Writes an error for the HTTP+JSON (REST) binding, with the HTTP status the A2A specification maps the error to (404 for task not found, 500 for internal and invalid-agent-response errors, 400 otherwise).
        private async Task SendJsonErrorAsync(HttpListenerContext context, Exception ex, object? id, CancellationToken token)
        {
            if (ex is MessageTooLargeException)
            {
                VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolA2A, VoltaicTelemetryNames.TransportA2AHttpJson, "too_large");
                context.Response.StatusCode = 413;
                await SendJsonAsync(context, A2ARestErrors.TooLargeBody(ex.Message), token).ConfigureAwait(false);
                return;
            }

            // HTTP+JSON errors use the google.rpc.Status shape with an ErrorInfo reason (A2A v1.0 section 11.6).
            JsonRpcError error = BuildErrorResponse(ex, id).Error!;
            A2AErrorCode code = Enum.IsDefined(typeof(A2AErrorCode), error.Code) ? (A2AErrorCode)error.Code : A2AErrorCode.InternalError;
            context.Response.StatusCode = A2ARestErrors.HttpStatus(code);
            await SendJsonAsync(context, A2ARestErrors.Body(code, error.Message, A2ARestErrors.Metadata(ex as A2AProtocolException)), token).ConfigureAwait(false);
        }

        // Writes an error for the JSON-RPC binding. JSON-RPC carries the error in the response body, so the HTTP status is 200, as JSON-RPC-over-HTTP clients expect.
        private async Task SendJsonRpcErrorAsync(HttpListenerContext context, Exception ex, object? id, CancellationToken token)
        {
            context.Response.StatusCode = 200;
            await SendJsonAsync(context, BuildErrorResponse(ex, id), token).ConfigureAwait(false);
        }


        private JsonRpcResponse BuildErrorResponse(Exception ex, object? id)
        {
            // Protocol errors carry their own message and data; anything else is reported generically so internal
            // details (exception messages from handlers or stores) never reach the caller. The detail is logged.
            if (!(ex is IJsonRpcErrorProvider))
            {
                LogMessage($"A2A internal error: {ex}");
            }

            JsonRpcError error = ex is IJsonRpcErrorProvider provider
                ? provider.ToJsonRpcError()
                : new JsonRpcError { Code = (int)A2AErrorCode.InternalError, Message = "Internal error" };

            return new JsonRpcResponse { Id = id, Error = error };
        }

        private async Task SendJsonAsync(HttpListenerContext context, object value, CancellationToken token)
        {
            string json = VoltaicJsonSerializer.Serialize(value, A2AJson.DefaultOptions);
            byte[] buffer = Encoding.UTF8.GetBytes(json);
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            context.Response.Close();
        }

        private async Task SendTextAsync(HttpListenerContext context, int statusCode, string text, CancellationToken token)
        {
            byte[] buffer = Encoding.UTF8.GetBytes(text);
            context.Response.StatusCode = statusCode;
            context.Response.ContentType = "text/plain";
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            context.Response.Close();
        }

        private static async Task SendSseJsonAsync(HttpListenerResponse response, object value, CancellationToken token)
        {
            string json = VoltaicJsonSerializer.Serialize(value, A2AJson.DefaultOptions);
            byte[] buffer = Encoding.UTF8.GetBytes($"data: {json}\n\n");
            await response.OutputStream.WriteAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            await response.OutputStream.FlushAsync(token).ConfigureAwait(false);
        }

        private void AddCors(HttpListenerContext context)
        {
            HttpAccessGuard.ApplyCorsHeaders(context, EnableCors, CorsHeaders);
        }

        private static bool IsPublicAgentCardRequest(HttpListenerRequest request)
        {
            return request.HttpMethod == "GET" && StringComparer.OrdinalIgnoreCase.Equals(request.Url?.AbsolutePath, A2AProtocol.AgentCardPath);
        }

        private static string NormalizePath(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return "/";
            return path.StartsWith("/", StringComparison.Ordinal) ? path : "/" + path;
        }

        private static int? TryParseInt(string? value)
        {
            return Int32.TryParse(value, out int parsed) ? parsed : null;
        }

        private static bool? TryParseBool(string? value)
        {
            return Boolean.TryParse(value, out bool parsed) ? parsed : null;
        }

        private static DateTimeOffset? TryParseDateTimeOffset(string? value)
        {
            return DateTimeOffset.TryParse(value, out DateTimeOffset parsed) ? parsed : null;
        }

        private static TaskState? TryParseTaskState(string? value)
        {
            if (String.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            try
            {
                return VoltaicJsonSerializer.Deserialize<TaskState>($"\"{value}\"", A2AJson.DefaultOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool IsTerminal(TaskState state)
        {
            return state == TaskState.Completed ||
                state == TaskState.Failed ||
                state == TaskState.Canceled ||
                state == TaskState.Rejected;
        }
    }
}
