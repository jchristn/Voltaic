namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Google.Protobuf;
    using Google.Protobuf.WellKnownTypes;
    using GrpcWire = Voltaic.A2A.Grpc;

    internal static partial class A2AGrpcWire
    {
        public const string StatusDetailsTrailer = "grpc-status-details-bin";

        /// <summary>
        /// The <c>grpc-status-details-bin</c> value of an error, or null. Only a refused version has one: its status is
        /// shared with other errors, and the client needs the supported versions.
        /// </summary>
        public static string? EncodeStatusDetails(Exception ex, string message)
        {
            if (!(ex is A2AProtocolException error) || error.ErrorCode != A2AErrorCode.VersionNotSupported) return null;

            GrpcWire.RpcErrorInfo info = new GrpcWire.RpcErrorInfo { Reason = A2ARestErrors.Reason(error.ErrorCode), Domain = A2ARestErrors.Domain };
            foreach (KeyValuePair<string, string> item in A2ARestErrors.Metadata(error)) info.Metadata[item.Key] = item.Value;
            GrpcWire.RpcStatus status = new GrpcWire.RpcStatus { Code = ToGrpcStatus(ex), Message = message };
            status.Details.Add(new Any { TypeUrl = A2ARestErrors.ErrorInfoType, Value = info.ToByteString() });
            return Convert.ToBase64String(status.ToByteArray()).TrimEnd('=');
        }

        /// <summary>
        /// Reads a refused version from <c>grpc-status-details-bin</c>. Returns null for any other or unreadable value.
        /// </summary>
        public static A2AProtocolException? DecodeVersionError(string? details, string message)
        {
            if (String.IsNullOrEmpty(details)) return null;
            try
            {
                byte[] bytes = Convert.FromBase64String(details.PadRight(details.Length + (4 - details.Length % 4) % 4, '='));
                foreach (Any detail in GrpcWire.RpcStatus.Parser.ParseFrom(bytes).Details)
                {
                    if (detail.TypeUrl != A2ARestErrors.ErrorInfoType) continue;
                    GrpcWire.RpcErrorInfo info = GrpcWire.RpcErrorInfo.Parser.ParseFrom(detail.Value);
                    if (A2ARestErrors.FromReason(info.Reason) != A2AErrorCode.VersionNotSupported) continue;
                    string versions = info.Metadata.TryGetValue(A2AVersionCheck.DataKey, out string? value) ? value : String.Empty;
                    return A2AVersionCheck.Error(message, versions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList());
                }
            }
            catch (FormatException)
            {
            }
            catch (InvalidProtocolBufferException)
            {
            }

            return null;
        }
    }
}
