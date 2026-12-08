namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Google.Protobuf;
    using Google.Protobuf.WellKnownTypes;
    using GrpcWire = Voltaic.A2A.Grpc;

    internal static partial class A2AGrpcWire
    {
        public static GrpcWire.SendMessageRequest ToGrpc(SendMessageRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            GrpcWire.SendMessageRequest grpc = new GrpcWire.SendMessageRequest
            {
                Tenant = request.Tenant ?? string.Empty,
                Message = ToGrpc(request.Message)
            };
            if (request.Configuration != null) grpc.Configuration = ToGrpc(request.Configuration);
            if (request.Metadata != null) grpc.Metadata = ToGrpcStruct(request.Metadata);
            return grpc;
        }

        public static SendMessageRequest FromGrpc(GrpcWire.SendMessageRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new SendMessageRequest
            {
                Tenant = EmptyToNull(request.Tenant),
                Message = FromGrpc(request.Message),
                Configuration = request.Configuration != null ? FromGrpc(request.Configuration) : null,
                Metadata = FromGrpcStruct(request.Metadata)
            };
        }

        public static GrpcWire.SendMessageResponse ToGrpc(SendMessageResponse response)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            GrpcWire.SendMessageResponse grpc = new GrpcWire.SendMessageResponse();
            if (response.Task != null) grpc.Task = ToGrpc(response.Task);
            else if (response.Message != null) grpc.Message = ToGrpc(response.Message);
            return grpc;
        }

        public static SendMessageResponse FromGrpc(GrpcWire.SendMessageResponse response)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            return response.PayloadCase switch
            {
                GrpcWire.SendMessageResponse.PayloadOneofCase.Task => new SendMessageResponse { Task = FromGrpc(response.Task) },
                GrpcWire.SendMessageResponse.PayloadOneofCase.Message => new SendMessageResponse { Message = FromGrpc(response.Message) },
                _ => new SendMessageResponse()
            };
        }

        public static GrpcWire.StreamResponse ToGrpc(StreamResponse response)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            GrpcWire.StreamResponse grpc = new GrpcWire.StreamResponse();
            if (response.Task != null) grpc.Task = ToGrpc(response.Task);
            else if (response.Message != null) grpc.Message = ToGrpc(response.Message);
            else if (response.StatusUpdate != null) grpc.StatusUpdate = ToGrpc(response.StatusUpdate);
            else if (response.ArtifactUpdate != null) grpc.ArtifactUpdate = ToGrpc(response.ArtifactUpdate);
            return grpc;
        }

        public static StreamResponse FromGrpc(GrpcWire.StreamResponse response)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            return response.PayloadCase switch
            {
                GrpcWire.StreamResponse.PayloadOneofCase.Task => new StreamResponse { Task = FromGrpc(response.Task) },
                GrpcWire.StreamResponse.PayloadOneofCase.Message => new StreamResponse { Message = FromGrpc(response.Message) },
                GrpcWire.StreamResponse.PayloadOneofCase.StatusUpdate => new StreamResponse { StatusUpdate = FromGrpc(response.StatusUpdate) },
                GrpcWire.StreamResponse.PayloadOneofCase.ArtifactUpdate => new StreamResponse { ArtifactUpdate = FromGrpc(response.ArtifactUpdate) },
                _ => new StreamResponse()
            };
        }

        public static GrpcWire.GetTaskRequest ToGrpc(GetTaskRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            GrpcWire.GetTaskRequest grpc = new GrpcWire.GetTaskRequest
            {
                Tenant = request.Tenant ?? string.Empty,
                Id = request.Id ?? string.Empty
            };
            if (request.HistoryLength != null) grpc.HistoryLength = request.HistoryLength.Value;
            return grpc;
        }

        public static GetTaskRequest FromGrpc(GrpcWire.GetTaskRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new GetTaskRequest
            {
                Tenant = EmptyToNull(request.Tenant),
                Id = request.Id,
                HistoryLength = request.HasHistoryLength ? request.HistoryLength : null
            };
        }

        public static GrpcWire.ListTasksRequest ToGrpc(ListTasksRequest request)
        {
            request ??= new ListTasksRequest();
            GrpcWire.ListTasksRequest grpc = new GrpcWire.ListTasksRequest
            {
                Tenant = request.Tenant ?? string.Empty,
                ContextId = request.ContextId ?? string.Empty,
                Status = request.Status != null ? ToGrpc(request.Status.Value) : GrpcWire.TaskState.Unspecified,
                PageToken = request.PageToken ?? string.Empty
            };
            if (request.PageSize != null) grpc.PageSize = request.PageSize.Value;
            if (request.HistoryLength != null) grpc.HistoryLength = request.HistoryLength.Value;
            if (request.StatusTimestampAfter != null) grpc.StatusTimestampAfter = Timestamp.FromDateTimeOffset(request.StatusTimestampAfter.Value);
            if (request.IncludeArtifacts != null) grpc.IncludeArtifacts = request.IncludeArtifacts.Value;
            return grpc;
        }

        public static ListTasksRequest FromGrpc(GrpcWire.ListTasksRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new ListTasksRequest
            {
                Tenant = EmptyToNull(request.Tenant),
                ContextId = EmptyToNull(request.ContextId),
                Status = request.Status == GrpcWire.TaskState.Unspecified ? null : FromGrpc(request.Status),
                PageSize = request.HasPageSize ? request.PageSize : null,
                PageToken = EmptyToNull(request.PageToken),
                HistoryLength = request.HasHistoryLength ? request.HistoryLength : null,
                StatusTimestampAfter = request.StatusTimestampAfter?.ToDateTimeOffset(),
                IncludeArtifacts = request.HasIncludeArtifacts ? request.IncludeArtifacts : null
            };
        }

        public static GrpcWire.ListTasksResponse ToGrpc(ListTasksResponse response)
        {
            response ??= new ListTasksResponse();
            GrpcWire.ListTasksResponse grpc = new GrpcWire.ListTasksResponse
            {
                NextPageToken = response.NextPageToken ?? string.Empty,
                PageSize = response.PageSize,
                TotalSize = response.TotalSize
            };
            grpc.Tasks.Add(response.Tasks.Select(ToGrpc));
            return grpc;
        }

        public static ListTasksResponse FromGrpc(GrpcWire.ListTasksResponse response)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            return new ListTasksResponse
            {
                Tasks = response.Tasks.Select(FromGrpc).ToList(),
                NextPageToken = response.NextPageToken,
                PageSize = response.PageSize,
                TotalSize = response.TotalSize
            };
        }

        public static GrpcWire.CancelTaskRequest ToGrpc(CancelTaskRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            GrpcWire.CancelTaskRequest grpc = new GrpcWire.CancelTaskRequest
            {
                Tenant = request.Tenant ?? string.Empty,
                Id = request.Id ?? string.Empty
            };
            if (request.Metadata != null) grpc.Metadata = ToGrpcStruct(request.Metadata);
            return grpc;
        }

        public static CancelTaskRequest FromGrpc(GrpcWire.CancelTaskRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new CancelTaskRequest
            {
                Tenant = EmptyToNull(request.Tenant),
                Id = request.Id,
                Metadata = FromGrpcStruct(request.Metadata)
            };
        }

        public static GrpcWire.SubscribeToTaskRequest ToGrpc(SubscribeToTaskRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new GrpcWire.SubscribeToTaskRequest
            {
                Tenant = request.Tenant ?? string.Empty,
                Id = request.Id ?? string.Empty
            };
        }

        public static SubscribeToTaskRequest FromGrpc(GrpcWire.SubscribeToTaskRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new SubscribeToTaskRequest
            {
                Tenant = EmptyToNull(request.Tenant),
                Id = request.Id
            };
        }

        public static GrpcWire.GetExtendedAgentCardRequest ToGrpc(GetExtendedAgentCardRequest request)
        {
            request ??= new GetExtendedAgentCardRequest();
            return new GrpcWire.GetExtendedAgentCardRequest { Tenant = request.Tenant ?? string.Empty };
        }

        public static GetExtendedAgentCardRequest FromGrpc(GrpcWire.GetExtendedAgentCardRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new GetExtendedAgentCardRequest { Tenant = EmptyToNull(request.Tenant) };
        }

        public static GrpcWire.GetTaskPushNotificationConfigRequest ToGrpc(GetTaskPushNotificationConfigRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new GrpcWire.GetTaskPushNotificationConfigRequest
            {
                Tenant = request.Tenant ?? string.Empty,
                TaskId = request.TaskId ?? string.Empty,
                Id = request.ConfigId ?? string.Empty
            };
        }

        public static GetTaskPushNotificationConfigRequest FromGrpc(GrpcWire.GetTaskPushNotificationConfigRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new GetTaskPushNotificationConfigRequest
            {
                Tenant = EmptyToNull(request.Tenant),
                TaskId = request.TaskId,
                ConfigId = request.Id
            };
        }

        public static GrpcWire.ListTaskPushNotificationConfigsRequest ToGrpc(ListTaskPushNotificationConfigRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new GrpcWire.ListTaskPushNotificationConfigsRequest
            {
                Tenant = request.Tenant ?? string.Empty,
                TaskId = request.TaskId ?? string.Empty
            };
        }

        public static ListTaskPushNotificationConfigRequest FromGrpc(GrpcWire.ListTaskPushNotificationConfigsRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new ListTaskPushNotificationConfigRequest
            {
                Tenant = EmptyToNull(request.Tenant),
                TaskId = request.TaskId
            };
        }

        public static GrpcWire.ListTaskPushNotificationConfigsResponse ToGrpc(ListTaskPushNotificationConfigResponse response)
        {
            response ??= new ListTaskPushNotificationConfigResponse();
            GrpcWire.ListTaskPushNotificationConfigsResponse grpc = new GrpcWire.ListTaskPushNotificationConfigsResponse();
            grpc.Configs.Add(response.Configs.Select(ToGrpc));
            return grpc;
        }

        public static ListTaskPushNotificationConfigResponse FromGrpc(GrpcWire.ListTaskPushNotificationConfigsResponse response)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            return new ListTaskPushNotificationConfigResponse
            {
                Configs = response.Configs.Select(FromGrpc).ToList()
            };
        }

        public static GrpcWire.DeleteTaskPushNotificationConfigRequest ToGrpc(DeleteTaskPushNotificationConfigRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new GrpcWire.DeleteTaskPushNotificationConfigRequest
            {
                Tenant = request.Tenant ?? string.Empty,
                TaskId = request.TaskId ?? string.Empty,
                Id = request.ConfigId ?? string.Empty
            };
        }

        public static DeleteTaskPushNotificationConfigRequest FromGrpc(GrpcWire.DeleteTaskPushNotificationConfigRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new DeleteTaskPushNotificationConfigRequest
            {
                Tenant = EmptyToNull(request.Tenant),
                TaskId = request.TaskId,
                ConfigId = request.Id
            };
        }

        public static GrpcWire.TaskPushNotificationConfig ToGrpc(CreateTaskPushNotificationConfigRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new GrpcWire.TaskPushNotificationConfig
            {
                Tenant = request.Tenant ?? string.Empty,
                Id = String.IsNullOrWhiteSpace(request.ConfigId) ? request.Config.Id ?? string.Empty : request.ConfigId,
                TaskId = request.TaskId ?? string.Empty,
                Url = request.Config.Url ?? string.Empty,
                Token = request.Config.Token ?? string.Empty,
                Authentication = request.Config.Authentication != null ? ToGrpc(request.Config.Authentication) : null
            };
        }

        public static CreateTaskPushNotificationConfigRequest ToCreateRequest(GrpcWire.TaskPushNotificationConfig config)
        {
            TaskPushNotificationConfig model = FromGrpc(config);
            return new CreateTaskPushNotificationConfigRequest
            {
                Tenant = model.Tenant,
                TaskId = model.TaskId,
                ConfigId = model.Id,
                Config = model.PushNotificationConfig
            };
        }

        public static GrpcWire.AgentCard ToGrpc(AgentCard card)
        {
            if (card == null) throw new ArgumentNullException(nameof(card));
            GrpcWire.AgentCard grpc = new GrpcWire.AgentCard
            {
                Name = card.Name ?? string.Empty,
                Description = card.Description ?? string.Empty,
                Version = card.Version ?? string.Empty,
                Capabilities = ToGrpc(card.Capabilities)
            };
            if (card.DocumentationUrl != null) grpc.DocumentationUrl = card.DocumentationUrl;
            if (card.IconUrl != null) grpc.IconUrl = card.IconUrl;
            if (card.Provider != null) grpc.Provider = ToGrpc(card.Provider);
            grpc.SupportedInterfaces.Add(card.SupportedInterfaces.Select(ToGrpc));
            grpc.DefaultInputModes.Add(card.DefaultInputModes ?? Enumerable.Empty<string>());
            grpc.DefaultOutputModes.Add(card.DefaultOutputModes ?? Enumerable.Empty<string>());
            grpc.Skills.Add(card.Skills.Select(ToGrpc));
            if (card.SecuritySchemes != null)
            {
                foreach (KeyValuePair<string, SecurityScheme> item in card.SecuritySchemes)
                {
                    grpc.SecuritySchemes[item.Key] = ToGrpc(item.Value);
                }
            }

            if (card.SecurityRequirements != null) grpc.SecurityRequirements.Add(card.SecurityRequirements.Select(ToGrpc));
            if (card.Signatures != null) grpc.Signatures.Add(card.Signatures.Select(ToGrpc));
            return grpc;
        }

        public static AgentCard FromGrpc(GrpcWire.AgentCard card)
        {
            if (card == null) throw new ArgumentNullException(nameof(card));
            return new AgentCard
            {
                Name = card.Name,
                Description = card.Description,
                Version = card.Version,
                DocumentationUrl = card.HasDocumentationUrl ? card.DocumentationUrl : null,
                IconUrl = card.HasIconUrl ? card.IconUrl : null,
                SupportedInterfaces = card.SupportedInterfaces.Select(FromGrpc).ToList(),
                Provider = card.Provider != null ? FromGrpc(card.Provider) : null,
                Capabilities = FromGrpc(card.Capabilities),
                DefaultInputModes = card.DefaultInputModes.ToList(),
                DefaultOutputModes = card.DefaultOutputModes.ToList(),
                Skills = card.Skills.Select(FromGrpc).ToList(),
                SecuritySchemes = card.SecuritySchemes.Count > 0 ? card.SecuritySchemes.ToDictionary(item => item.Key, item => FromGrpc(item.Value), StringComparer.Ordinal) : null,
                SecurityRequirements = card.SecurityRequirements.Count > 0 ? card.SecurityRequirements.Select(FromGrpc).ToList() : null,
                Signatures = card.Signatures.Count > 0 ? card.Signatures.Select(FromGrpc).ToList() : null
            };
        }

        private static GrpcWire.SendMessageConfiguration ToGrpc(SendMessageConfiguration configuration)
        {
            GrpcWire.SendMessageConfiguration grpc = new GrpcWire.SendMessageConfiguration
            {
                ReturnImmediately = configuration.ReturnImmediately
            };
            if (configuration.AcceptedOutputModes != null) grpc.AcceptedOutputModes.Add(configuration.AcceptedOutputModes);
            if (configuration.HistoryLength != null) grpc.HistoryLength = configuration.HistoryLength.Value;
            if (configuration.PushNotificationConfig != null)
            {
                grpc.TaskPushNotificationConfig = new GrpcWire.TaskPushNotificationConfig
                {
                    Id = configuration.PushNotificationConfig.Id ?? string.Empty,
                    Url = configuration.PushNotificationConfig.Url ?? string.Empty,
                    Token = configuration.PushNotificationConfig.Token ?? string.Empty,
                    Authentication = configuration.PushNotificationConfig.Authentication != null ? ToGrpc(configuration.PushNotificationConfig.Authentication) : null
                };
            }

            return grpc;
        }

        private static SendMessageConfiguration FromGrpc(GrpcWire.SendMessageConfiguration configuration)
        {
            return new SendMessageConfiguration
            {
                AcceptedOutputModes = configuration.AcceptedOutputModes.Count > 0 ? configuration.AcceptedOutputModes.ToList() : null,
                HistoryLength = configuration.HasHistoryLength ? configuration.HistoryLength : null,
                ReturnImmediately = configuration.ReturnImmediately,
                PushNotificationConfig = configuration.TaskPushNotificationConfig != null
                    ? FromGrpc(configuration.TaskPushNotificationConfig).PushNotificationConfig
                    : null
            };
        }
    }
}
