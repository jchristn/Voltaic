namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Google.Protobuf;
    using Google.Protobuf.WellKnownTypes;
    using Voltaic.Core;
    using GrpcWire = Voltaic.A2A.Grpc;

    internal static partial class A2AGrpcWire
    {
        public static GrpcWire.Task ToGrpc(AgentTask task)
        {
            GrpcWire.Task grpc = new GrpcWire.Task
            {
                Id = task.Id ?? string.Empty,
                ContextId = task.ContextId ?? string.Empty,
                Status = ToGrpc(task.Status)
            };
            if (task.Artifacts != null) grpc.Artifacts.Add(task.Artifacts.Select(ToGrpc));
            if (task.History != null) grpc.History.Add(task.History.Select(ToGrpc));
            if (task.Metadata != null) grpc.Metadata = ToGrpcStruct(task.Metadata);
            return grpc;
        }

        public static AgentTask FromGrpc(GrpcWire.Task task)
        {
            return new AgentTask
            {
                Id = task.Id,
                ContextId = task.ContextId,
                Status = FromGrpc(task.Status),
                Artifacts = task.Artifacts.Count > 0 ? task.Artifacts.Select(FromGrpc).ToList() : null,
                History = task.History.Count > 0 ? task.History.Select(FromGrpc).ToList() : null,
                Metadata = FromGrpcStruct(task.Metadata)
            };
        }

        private static GrpcWire.TaskStatus ToGrpc(TaskStatus status)
        {
            status ??= new TaskStatus();
            GrpcWire.TaskStatus grpc = new GrpcWire.TaskStatus
            {
                State = ToGrpc(status.State)
            };
            if (status.Message != null) grpc.Message = ToGrpc(status.Message);
            if (status.Timestamp != null) grpc.Timestamp = Timestamp.FromDateTimeOffset(status.Timestamp.Value);
            return grpc;
        }

        private static TaskStatus FromGrpc(GrpcWire.TaskStatus status)
        {
            status ??= new GrpcWire.TaskStatus();
            return new TaskStatus
            {
                State = FromGrpc(status.State),
                Message = status.Message != null ? FromGrpc(status.Message) : null,
                Timestamp = status.Timestamp?.ToDateTimeOffset()
            };
        }

        private static GrpcWire.Part ToGrpc(Part part)
        {
            GrpcWire.Part grpc = new GrpcWire.Part
            {
                Filename = part.Filename ?? string.Empty,
                MediaType = part.MediaType ?? string.Empty
            };

            if (part.Text != null) grpc.Text = part.Text;
            else if (part.Raw != null) grpc.Raw = ByteString.CopyFrom(part.Raw);
            else if (part.Url != null) grpc.Url = part.Url;
            else if (part.Data != null) grpc.Data = ToGrpcValue(part.Data);
            if (part.Metadata != null) grpc.Metadata = ToGrpcStruct(part.Metadata);
            return grpc;
        }

        private static Part FromGrpc(GrpcWire.Part part)
        {
            Part model = new Part
            {
                Filename = EmptyToNull(part.Filename),
                MediaType = EmptyToNull(part.MediaType),
                Metadata = FromGrpcStruct(part.Metadata)
            };

            switch (part.ContentCase)
            {
                case GrpcWire.Part.ContentOneofCase.Text:
                    model.Text = part.Text;
                    break;
                case GrpcWire.Part.ContentOneofCase.Raw:
                    model.Raw = part.Raw.ToByteArray();
                    break;
                case GrpcWire.Part.ContentOneofCase.Url:
                    model.Url = part.Url;
                    break;
                case GrpcWire.Part.ContentOneofCase.Data:
                    model.Data = ToObject(part.Data);
                    break;
            }

            return model;
        }

        private static GrpcWire.Message ToGrpc(Message message)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            GrpcWire.Message grpc = new GrpcWire.Message
            {
                MessageId = message.MessageId ?? string.Empty,
                ContextId = message.ContextId ?? string.Empty,
                TaskId = message.TaskId ?? string.Empty,
                Role = ToGrpc(message.Role)
            };
            grpc.Parts.Add(message.Parts.Select(ToGrpc));
            if (message.Metadata != null) grpc.Metadata = ToGrpcStruct(message.Metadata);
            if (message.Extensions != null) grpc.Extensions.Add(message.Extensions);
            if (message.ReferenceTaskIds != null) grpc.ReferenceTaskIds.Add(message.ReferenceTaskIds);
            return grpc;
        }

        private static Message FromGrpc(GrpcWire.Message message)
        {
            if (message == null) return new Message();
            return new Message
            {
                MessageId = message.MessageId,
                ContextId = EmptyToNull(message.ContextId),
                TaskId = EmptyToNull(message.TaskId),
                Role = FromGrpc(message.Role),
                Parts = message.Parts.Select(FromGrpc).ToList(),
                Metadata = FromGrpcStruct(message.Metadata),
                Extensions = message.Extensions.Count > 0 ? message.Extensions.ToList() : null,
                ReferenceTaskIds = message.ReferenceTaskIds.Count > 0 ? message.ReferenceTaskIds.ToList() : null
            };
        }

        private static GrpcWire.Artifact ToGrpc(Artifact artifact)
        {
            GrpcWire.Artifact grpc = new GrpcWire.Artifact
            {
                ArtifactId = artifact.ArtifactId ?? string.Empty,
                Name = artifact.Name ?? string.Empty,
                Description = artifact.Description ?? string.Empty
            };
            grpc.Parts.Add(artifact.Parts.Select(ToGrpc));
            if (artifact.Metadata != null) grpc.Metadata = ToGrpcStruct(artifact.Metadata);
            if (artifact.Extensions != null) grpc.Extensions.Add(artifact.Extensions);
            return grpc;
        }

        private static Artifact FromGrpc(GrpcWire.Artifact artifact)
        {
            return new Artifact
            {
                ArtifactId = artifact.ArtifactId,
                Name = EmptyToNull(artifact.Name),
                Description = EmptyToNull(artifact.Description),
                Parts = artifact.Parts.Select(FromGrpc).ToList(),
                Metadata = FromGrpcStruct(artifact.Metadata),
                Extensions = artifact.Extensions.Count > 0 ? artifact.Extensions.ToList() : null
            };
        }

        private static GrpcWire.TaskStatusUpdateEvent ToGrpc(TaskStatusUpdateEvent update)
        {
            GrpcWire.TaskStatusUpdateEvent grpc = new GrpcWire.TaskStatusUpdateEvent
            {
                TaskId = update.TaskId ?? string.Empty,
                ContextId = update.ContextId ?? string.Empty,
                Status = ToGrpc(update.Status)
            };
            if (update.Metadata != null) grpc.Metadata = ToGrpcStruct(update.Metadata);
            return grpc;
        }

        private static TaskStatusUpdateEvent FromGrpc(GrpcWire.TaskStatusUpdateEvent update)
        {
            return new TaskStatusUpdateEvent
            {
                TaskId = update.TaskId,
                ContextId = update.ContextId,
                Status = FromGrpc(update.Status),
                Metadata = FromGrpcStruct(update.Metadata)
            };
        }

        private static GrpcWire.TaskArtifactUpdateEvent ToGrpc(TaskArtifactUpdateEvent update)
        {
            GrpcWire.TaskArtifactUpdateEvent grpc = new GrpcWire.TaskArtifactUpdateEvent
            {
                TaskId = update.TaskId ?? string.Empty,
                ContextId = update.ContextId ?? string.Empty,
                Artifact = ToGrpc(update.Artifact),
                Append = update.Append,
                LastChunk = update.LastChunk
            };
            if (update.Metadata != null) grpc.Metadata = ToGrpcStruct(update.Metadata);
            return grpc;
        }

        private static TaskArtifactUpdateEvent FromGrpc(GrpcWire.TaskArtifactUpdateEvent update)
        {
            return new TaskArtifactUpdateEvent
            {
                TaskId = update.TaskId,
                ContextId = update.ContextId,
                Artifact = FromGrpc(update.Artifact),
                Append = update.Append,
                LastChunk = update.LastChunk,
                Metadata = FromGrpcStruct(update.Metadata)
            };
        }

        private static GrpcWire.AuthenticationInfo ToGrpc(AuthenticationInfo authentication)
        {
            return new GrpcWire.AuthenticationInfo
            {
                Scheme = authentication.Scheme ?? string.Empty,
                Credentials = authentication.Credentials ?? string.Empty
            };
        }

        private static AuthenticationInfo FromGrpc(GrpcWire.AuthenticationInfo authentication)
        {
            return new AuthenticationInfo
            {
                Scheme = authentication.Scheme,
                Credentials = EmptyToNull(authentication.Credentials)
            };
        }

        public static GrpcWire.TaskPushNotificationConfig ToGrpc(TaskPushNotificationConfig config)
        {
            GrpcWire.TaskPushNotificationConfig grpc = new GrpcWire.TaskPushNotificationConfig
            {
                Tenant = config.Tenant ?? string.Empty,
                Id = config.Id ?? string.Empty,
                TaskId = config.TaskId ?? string.Empty,
                Url = config.PushNotificationConfig.Url ?? string.Empty,
                Token = config.PushNotificationConfig.Token ?? string.Empty,
                Authentication = config.PushNotificationConfig.Authentication != null ? ToGrpc(config.PushNotificationConfig.Authentication) : null
            };
            return grpc;
        }

        public static TaskPushNotificationConfig FromGrpc(GrpcWire.TaskPushNotificationConfig config)
        {
            return new TaskPushNotificationConfig
            {
                Id = config.Id,
                TaskId = config.TaskId,
                Tenant = EmptyToNull(config.Tenant),
                PushNotificationConfig = new PushNotificationConfig
                {
                    Id = EmptyToNull(config.Id),
                    Url = config.Url,
                    Token = EmptyToNull(config.Token),
                    Authentication = config.Authentication != null ? FromGrpc(config.Authentication) : null
                }
            };
        }

        private static GrpcWire.TaskState ToGrpc(TaskState state)
        {
            return (GrpcWire.TaskState)(int)state;
        }

        private static TaskState FromGrpc(GrpcWire.TaskState state)
        {
            return (TaskState)(int)state;
        }

        private static GrpcWire.Role ToGrpc(Role role)
        {
            return (GrpcWire.Role)(int)role;
        }

        private static Role FromGrpc(GrpcWire.Role role)
        {
            return (Role)(int)role;
        }

        private static Struct? ToGrpcStruct(Dictionary<string, object?>? values)
        {
            if (values == null || values.Count == 0)
            {
                return null;
            }

            Struct structure = new Struct();
            foreach (KeyValuePair<string, object?> item in values)
            {
                structure.Fields[item.Key] = ToGrpcValue(item.Value);
            }

            return structure;
        }

        private static Dictionary<string, object?>? FromGrpcStruct(Struct? structure)
        {
            if (structure == null || structure.Fields.Count == 0)
            {
                return null;
            }

            Dictionary<string, object?> values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Value> item in structure.Fields)
            {
                values[item.Key] = ToObject(item.Value);
            }

            return values;
        }

        private static Value ToGrpcValue(object? element)
        {
            // Normalize any value (primitive, POCO, dictionary, list, or a deserialized JSON value)
            // through JSON, then build the protobuf Value with the streaming reader. This is DOM-free
            // and handles deserialized JSON values transparently.
            string json = VoltaicJsonSerializer.Serialize(element, A2AJson.DefaultOptions);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            Utf8JsonReader reader = new Utf8JsonReader(bytes);
            reader.Read();
            return ReadGrpcValue(ref reader);
        }

        private static Value ReadGrpcValue(ref Utf8JsonReader reader)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    Struct structure = new Struct();
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                    {
                        string name = reader.GetString() ?? string.Empty;
                        reader.Read();
                        structure.Fields[name] = ReadGrpcValue(ref reader);
                    }
                    return new Value { StructValue = structure };
                case JsonTokenType.StartArray:
                    ListValue list = new ListValue();
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        list.Values.Add(ReadGrpcValue(ref reader));
                    }
                    return new Value { ListValue = list };
                case JsonTokenType.String:
                    return new Value { StringValue = reader.GetString() ?? string.Empty };
                case JsonTokenType.Number:
                    return new Value { NumberValue = reader.GetDouble() };
                case JsonTokenType.True:
                    return new Value { BoolValue = true };
                case JsonTokenType.False:
                    return new Value { BoolValue = false };
                default:
                    return new Value { NullValue = NullValue.NullValue };
            }
        }

        private static object? ToObject(Value value)
        {
            if (value == null)
            {
                return null;
            }

            return value.KindCase switch
            {
                Value.KindOneofCase.BoolValue => value.BoolValue,
                Value.KindOneofCase.NumberValue => value.NumberValue,
                Value.KindOneofCase.StringValue => value.StringValue,
                Value.KindOneofCase.StructValue => value.StructValue.Fields.ToDictionary(item => item.Key, item => ToObject(item.Value), StringComparer.Ordinal),
                Value.KindOneofCase.ListValue => value.ListValue.Values.Select(ToObject).ToList(),
                _ => null
            };
        }

        private static string? EmptyToNull(string value)
        {
            return String.IsNullOrEmpty(value) ? null : value;
        }
    }
}
