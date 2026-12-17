namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Google.Protobuf;
    using Voltaic.Core;
    using GrpcWire = Voltaic.A2A.Grpc;

    internal static partial class A2AGrpcWire
    {
        public const string ContentType = "application/grpc";
        public const string ServiceName = "lf.a2a.v1.A2AService";
        public const string ServicePrefix = "/" + ServiceName + "/";
        public const string SendMessagePath = ServicePrefix + "SendMessage";
        public const string SendStreamingMessagePath = ServicePrefix + "SendStreamingMessage";
        public const string GetTaskPath = ServicePrefix + "GetTask";
        public const string ListTasksPath = ServicePrefix + "ListTasks";
        public const string CancelTaskPath = ServicePrefix + "CancelTask";
        public const string SubscribeToTaskPath = ServicePrefix + "SubscribeToTask";
        public const string CreateTaskPushNotificationConfigPath = ServicePrefix + "CreateTaskPushNotificationConfig";
        public const string GetTaskPushNotificationConfigPath = ServicePrefix + "GetTaskPushNotificationConfig";
        public const string ListTaskPushNotificationConfigsPath = ServicePrefix + "ListTaskPushNotificationConfigs";
        public const string GetExtendedAgentCardPath = ServicePrefix + "GetExtendedAgentCard";
        public const string DeleteTaskPushNotificationConfigPath = ServicePrefix + "DeleteTaskPushNotificationConfig";

        public static byte[] EncodeMessage(IMessage message)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            return EncodePayload(message.ToByteArray());
        }

        public static byte[] EncodePayload(byte[] payload)
        {
            payload ??= Array.Empty<byte>();
            byte[] frame = new byte[payload.Length + 5];
            frame[0] = 0;
            frame[1] = (byte)((payload.Length >> 24) & 0xff);
            frame[2] = (byte)((payload.Length >> 16) & 0xff);
            frame[3] = (byte)((payload.Length >> 8) & 0xff);
            frame[4] = (byte)(payload.Length & 0xff);
            Buffer.BlockCopy(payload, 0, frame, 5, payload.Length);
            return frame;
        }

        public static byte[] DecodeSinglePayload(byte[] body)
        {
            List<byte[]> frames = DecodePayloads(body);
            if (frames.Count != 1)
            {
                throw A2AProtocolException.InvalidParams($"Expected one gRPC message frame, found {frames.Count}.");
            }

            return frames[0];
        }

        public static List<byte[]> DecodePayloads(byte[] body)
        {
            body ??= Array.Empty<byte>();
            List<byte[]> frames = new List<byte[]>();
            int offset = 0;
            while (offset < body.Length)
            {
                if (body.Length - offset < 5)
                {
                    throw A2AProtocolException.InvalidParams("Incomplete gRPC frame header.");
                }

                if (body[offset] != 0)
                {
                    throw A2AProtocolException.InvalidParams("Compressed gRPC frames are not supported.");
                }

                int length =
                    (body[offset + 1] << 24) |
                    (body[offset + 2] << 16) |
                    (body[offset + 3] << 8) |
                    body[offset + 4];
                offset += 5;
                if (length < 0 || body.Length - offset < length)
                {
                    throw A2AProtocolException.InvalidParams("Incomplete gRPC frame payload.");
                }

                byte[] payload = new byte[length];
                Buffer.BlockCopy(body, offset, payload, 0, length);
                frames.Add(payload);
                offset += length;
            }

            return frames;
        }

        public static async IAsyncEnumerable<byte[]> ReadPayloadsAsync(Stream stream, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            byte[] header = new byte[5];
            while (!token.IsCancellationRequested)
            {
                int headerBytes = await ReadAtLeastOneThenExactAsync(stream, header, token).ConfigureAwait(false);
                if (headerBytes == 0)
                {
                    yield break;
                }

                if (header[0] != 0)
                {
                    throw A2AProtocolException.InvalidParams("Compressed gRPC frames are not supported.");
                }

                int length =
                    (header[1] << 24) |
                    (header[2] << 16) |
                    (header[3] << 8) |
                    header[4];
                byte[] payload = new byte[length];
                await ReadExactAsync(stream, payload, token).ConfigureAwait(false);
                yield return payload;
            }
        }

        public static void ConfigureGrpcRequest(HttpRequestMessage request)
        {
            request.Version = new Version(2, 0);
            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            request.Headers.TryAddWithoutValidation("te", "trailers");
            request.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, A2AProtocol.ProtocolVersion);
        }

        public static void EnsureGrpcSuccess(HttpResponseMessage response)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));

            string? status = GetGrpcHeader(response, "grpc-status");
            if (String.IsNullOrEmpty(status) || status == "0")
            {
                return;
            }

            string message = Uri.UnescapeDataString(GetGrpcHeader(response, "grpc-message") ?? "gRPC request failed.");
            throw DecodeError(GetGrpcHeader(response, StatusDetailsTrailer), message) ?? new A2AProtocolException(FromGrpcStatus(status), message);
        }

        public static int ToGrpcStatus(Exception ex)
        {
            if (ex is A2AAgentNotFoundException) return 5;
            if (ex is A2AProtocolException protocolException)
            {
                return protocolException.ErrorCode switch
                {
                    A2AErrorCode.InvalidParams => 3,
                    A2AErrorCode.TaskNotFound => 5,
                    A2AErrorCode.MethodNotFound => 12,
                    A2AErrorCode.UnsupportedOperation => 12,
                    A2AErrorCode.TaskNotCancelable => 9,
                    A2AErrorCode.PushNotificationNotSupported => 9,
                    A2AErrorCode.ExtendedAgentCardNotConfigured => 9,
                    A2AErrorCode.VersionNotSupported => 9,
                    _ => 13
                };
            }

            if (ex is MessageTooLargeException) return 8;
            if (ex is InvalidProtocolBufferException) return 3;
            if (ex is OperationCanceledException) return 1;
            return 13;
        }

        public static A2AErrorCode FromGrpcStatus(string status)
        {
            return status switch
            {
                "3" => A2AErrorCode.InvalidParams,
                "5" => A2AErrorCode.TaskNotFound,
                "9" => A2AErrorCode.UnsupportedOperation,
                "12" => A2AErrorCode.UnsupportedOperation,
                _ => A2AErrorCode.InternalError
            };
        }

        private static async Task<int> ReadAtLeastOneThenExactAsync(Stream stream, byte[] buffer, CancellationToken token)
        {
            int read = await stream.ReadAsync(buffer, 0, 1, token).ConfigureAwait(false);
            if (read == 0)
            {
                return 0;
            }

            await ReadExactAsync(stream, buffer, 1, buffer.Length - 1, token).ConfigureAwait(false);
            return buffer.Length;
        }

        private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken token)
        {
            await ReadExactAsync(stream, buffer, 0, buffer.Length, token).ConfigureAwait(false);
        }

        private static async Task ReadExactAsync(Stream stream, byte[] buffer, int offset, int length, CancellationToken token)
        {
            int read = 0;
            while (read < length)
            {
                int bytes = await stream.ReadAsync(buffer, offset + read, length - read, token).ConfigureAwait(false);
                if (bytes == 0)
                {
                    throw new EndOfStreamException("gRPC stream ended before a full message frame was received.");
                }

                read += bytes;
            }
        }

        private static string? GetGrpcHeader(HttpResponseMessage response, string name)
        {
            if (response.TrailingHeaders.TryGetValues(name, out IEnumerable<string>? trailers))
            {
                return trailers.FirstOrDefault();
            }

            if (response.Headers.TryGetValues(name, out IEnumerable<string>? headers))
            {
                return headers.FirstOrDefault();
            }

            return null;
        }
    }
}
