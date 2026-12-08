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
        private static GrpcWire.AgentInterface ToGrpc(AgentInterface item)
        {
            return new GrpcWire.AgentInterface
            {
                Url = item.Url ?? string.Empty,
                ProtocolBinding = item.ProtocolBinding ?? string.Empty,
                Tenant = item.Tenant ?? string.Empty,
                ProtocolVersion = item.ProtocolVersion ?? A2AProtocol.ProtocolVersion
            };
        }

        private static AgentInterface FromGrpc(GrpcWire.AgentInterface item)
        {
            return new AgentInterface
            {
                Url = item.Url,
                ProtocolBinding = item.ProtocolBinding,
                Tenant = EmptyToNull(item.Tenant),
                ProtocolVersion = item.ProtocolVersion
            };
        }

        private static GrpcWire.AgentProvider ToGrpc(AgentProvider provider)
        {
            return new GrpcWire.AgentProvider
            {
                Organization = provider.Organization ?? string.Empty,
                Url = provider.Url ?? string.Empty
            };
        }

        private static AgentProvider FromGrpc(GrpcWire.AgentProvider provider)
        {
            return new AgentProvider
            {
                Organization = provider.Organization,
                Url = EmptyToNull(provider.Url)
            };
        }

        private static GrpcWire.AgentCapabilities ToGrpc(AgentCapabilities capabilities)
        {
            capabilities ??= new AgentCapabilities();
            GrpcWire.AgentCapabilities grpc = new GrpcWire.AgentCapabilities();
            if (capabilities.Streaming != null) grpc.Streaming = capabilities.Streaming.Value;
            if (capabilities.PushNotifications != null) grpc.PushNotifications = capabilities.PushNotifications.Value;
            if (capabilities.ExtendedAgentCard != null) grpc.ExtendedAgentCard = capabilities.ExtendedAgentCard.Value;
            if (capabilities.Extensions != null) grpc.Extensions.Add(capabilities.Extensions.Select(ToGrpc));
            return grpc;
        }

        private static AgentCapabilities FromGrpc(GrpcWire.AgentCapabilities capabilities)
        {
            capabilities ??= new GrpcWire.AgentCapabilities();
            return new AgentCapabilities
            {
                Streaming = capabilities.HasStreaming ? capabilities.Streaming : null,
                PushNotifications = capabilities.HasPushNotifications ? capabilities.PushNotifications : null,
                ExtendedAgentCard = capabilities.HasExtendedAgentCard ? capabilities.ExtendedAgentCard : null,
                Extensions = capabilities.Extensions.Count > 0 ? capabilities.Extensions.Select(FromGrpc).ToList() : null
            };
        }

        private static GrpcWire.AgentExtension ToGrpc(AgentExtension extension)
        {
            GrpcWire.AgentExtension grpc = new GrpcWire.AgentExtension
            {
                Uri = extension.Uri ?? string.Empty,
                Description = extension.Description ?? string.Empty,
                Required = extension.Required ?? false
            };
            if (extension.Params != null) grpc.Params = ToGrpcStruct(extension.Params);
            return grpc;
        }

        private static AgentExtension FromGrpc(GrpcWire.AgentExtension extension)
        {
            return new AgentExtension
            {
                Uri = extension.Uri,
                Description = EmptyToNull(extension.Description),
                Required = extension.Required,
                Params = FromGrpcStruct(extension.Params)
            };
        }

        private static GrpcWire.AgentSkill ToGrpc(AgentSkill skill)
        {
            GrpcWire.AgentSkill grpc = new GrpcWire.AgentSkill
            {
                Id = skill.Id ?? string.Empty,
                Name = skill.Name ?? string.Empty,
                Description = skill.Description ?? string.Empty
            };
            grpc.Tags.Add(skill.Tags ?? Enumerable.Empty<string>());
            if (skill.Examples != null) grpc.Examples.Add(skill.Examples);
            if (skill.InputModes != null) grpc.InputModes.Add(skill.InputModes);
            if (skill.OutputModes != null) grpc.OutputModes.Add(skill.OutputModes);
            if (skill.SecurityRequirements != null) grpc.SecurityRequirements.Add(skill.SecurityRequirements.Select(ToGrpc));
            return grpc;
        }

        private static AgentSkill FromGrpc(GrpcWire.AgentSkill skill)
        {
            return new AgentSkill
            {
                Id = skill.Id,
                Name = skill.Name,
                Description = skill.Description,
                Tags = skill.Tags.ToList(),
                Examples = skill.Examples.Count > 0 ? skill.Examples.ToList() : null,
                InputModes = skill.InputModes.Count > 0 ? skill.InputModes.ToList() : null,
                OutputModes = skill.OutputModes.Count > 0 ? skill.OutputModes.ToList() : null,
                SecurityRequirements = skill.SecurityRequirements.Count > 0 ? skill.SecurityRequirements.Select(FromGrpc).ToList() : null
            };
        }

        private static GrpcWire.AgentCardSignature ToGrpc(AgentCardSignature signature)
        {
            GrpcWire.AgentCardSignature grpc = new GrpcWire.AgentCardSignature
            {
                Protected = signature.Protected ?? string.Empty,
                Signature = signature.Signature ?? string.Empty
            };
            if (!String.IsNullOrWhiteSpace(signature.Header))
            {
                try
                {
                    Dictionary<string, object?>? header = VoltaicJsonSerializer.Deserialize<Dictionary<string, object?>>(signature.Header, A2AJson.DefaultOptions);
                    if (header != null)
                    {
                        grpc.Header = ToGrpcStruct(header);
                    }
                }
                catch (JsonException)
                {
                }
            }

            return grpc;
        }

        private static AgentCardSignature FromGrpc(GrpcWire.AgentCardSignature signature)
        {
            return new AgentCardSignature
            {
                Protected = signature.Protected,
                Signature = signature.Signature,
                Header = signature.Header != null ? VoltaicJsonSerializer.Serialize(FromGrpcStruct(signature.Header), A2AJson.DefaultOptions) : string.Empty
            };
        }

        private static GrpcWire.SecurityRequirement ToGrpc(SecurityRequirement requirement)
        {
            GrpcWire.SecurityRequirement grpc = new GrpcWire.SecurityRequirement();
            if (requirement.Schemes != null)
            {
                foreach (KeyValuePair<string, List<string>> item in requirement.Schemes)
                {
                    GrpcWire.StringList list = new GrpcWire.StringList();
                    if (item.Value != null) list.List.Add(item.Value);
                    grpc.Schemes[item.Key] = list;
                }
            }

            return grpc;
        }

        private static SecurityRequirement FromGrpc(GrpcWire.SecurityRequirement requirement)
        {
            return new SecurityRequirement
            {
                Schemes = requirement.Schemes.Count > 0
                    ? requirement.Schemes.ToDictionary(item => item.Key, item => item.Value.List.ToList(), StringComparer.Ordinal)
                    : null
            };
        }

        private static GrpcWire.SecurityScheme ToGrpc(SecurityScheme scheme)
        {
            GrpcWire.SecurityScheme grpc = new GrpcWire.SecurityScheme();
            switch (scheme.SchemeCase)
            {
                case SecuritySchemeCase.ApiKey:
                    grpc.ApiKeySecurityScheme = new GrpcWire.APIKeySecurityScheme
                    {
                        Name = scheme.ApiKeySecurityScheme!.Name ?? string.Empty,
                        Location = scheme.ApiKeySecurityScheme.In ?? string.Empty,
                        Description = scheme.ApiKeySecurityScheme.Description ?? string.Empty
                    };
                    break;
                case SecuritySchemeCase.HttpAuth:
                    grpc.HttpAuthSecurityScheme = new GrpcWire.HTTPAuthSecurityScheme
                    {
                        Scheme = scheme.HttpAuthSecurityScheme!.Scheme ?? string.Empty,
                        BearerFormat = scheme.HttpAuthSecurityScheme.BearerFormat ?? string.Empty,
                        Description = scheme.HttpAuthSecurityScheme.Description ?? string.Empty
                    };
                    break;
                case SecuritySchemeCase.OAuth2:
                    grpc.Oauth2SecurityScheme = new GrpcWire.OAuth2SecurityScheme
                    {
                        Description = scheme.OAuth2SecurityScheme!.Description ?? string.Empty,
                        Flows = ToGrpc(scheme.OAuth2SecurityScheme.Flows)
                    };
                    break;
                case SecuritySchemeCase.OpenIdConnect:
                    grpc.OpenIdConnectSecurityScheme = new GrpcWire.OpenIdConnectSecurityScheme
                    {
                        OpenIdConnectUrl = scheme.OpenIdConnectSecurityScheme!.OpenIdConnectUrl ?? string.Empty,
                        Description = scheme.OpenIdConnectSecurityScheme.Description ?? string.Empty
                    };
                    break;
                case SecuritySchemeCase.Mtls:
                    grpc.MtlsSecurityScheme = new GrpcWire.MutualTlsSecurityScheme
                    {
                        Description = scheme.MtlsSecurityScheme!.Description ?? string.Empty
                    };
                    break;
            }

            return grpc;
        }

        private static SecurityScheme FromGrpc(GrpcWire.SecurityScheme scheme)
        {
            return scheme.SchemeCase switch
            {
                GrpcWire.SecurityScheme.SchemeOneofCase.ApiKeySecurityScheme => new SecurityScheme
                {
                    ApiKeySecurityScheme = new ApiKeySecurityScheme
                    {
                        Name = scheme.ApiKeySecurityScheme.Name,
                        In = scheme.ApiKeySecurityScheme.Location,
                        Description = EmptyToNull(scheme.ApiKeySecurityScheme.Description)
                    }
                },
                GrpcWire.SecurityScheme.SchemeOneofCase.HttpAuthSecurityScheme => new SecurityScheme
                {
                    HttpAuthSecurityScheme = new HttpAuthSecurityScheme
                    {
                        Scheme = scheme.HttpAuthSecurityScheme.Scheme,
                        BearerFormat = EmptyToNull(scheme.HttpAuthSecurityScheme.BearerFormat),
                        Description = EmptyToNull(scheme.HttpAuthSecurityScheme.Description)
                    }
                },
                GrpcWire.SecurityScheme.SchemeOneofCase.Oauth2SecurityScheme => new SecurityScheme
                {
                    OAuth2SecurityScheme = new OAuth2SecurityScheme
                    {
                        Description = EmptyToNull(scheme.Oauth2SecurityScheme.Description),
                        Flows = FromGrpc(scheme.Oauth2SecurityScheme.Flows)
                    }
                },
                GrpcWire.SecurityScheme.SchemeOneofCase.OpenIdConnectSecurityScheme => new SecurityScheme
                {
                    OpenIdConnectSecurityScheme = new OpenIdConnectSecurityScheme
                    {
                        OpenIdConnectUrl = scheme.OpenIdConnectSecurityScheme.OpenIdConnectUrl,
                        Description = EmptyToNull(scheme.OpenIdConnectSecurityScheme.Description)
                    }
                },
                GrpcWire.SecurityScheme.SchemeOneofCase.MtlsSecurityScheme => new SecurityScheme
                {
                    MtlsSecurityScheme = new MutualTlsSecurityScheme
                    {
                        Description = EmptyToNull(scheme.MtlsSecurityScheme.Description)
                    }
                },
                _ => new SecurityScheme()
            };
        }

        private static GrpcWire.OAuthFlows ToGrpc(OAuthFlows flows)
        {
            flows ??= new OAuthFlows();
            GrpcWire.OAuthFlows grpc = new GrpcWire.OAuthFlows();
            if (flows.AuthorizationCode != null) grpc.AuthorizationCode = ToAuthorizationCodeGrpc(flows.AuthorizationCode);
            else if (flows.ClientCredentials != null) grpc.ClientCredentials = ToClientCredentialsGrpc(flows.ClientCredentials);
            else if (flows.DeviceCode != null) grpc.DeviceCode = ToDeviceCodeGrpc(flows.DeviceCode);
            else if (flows.Implicit != null) grpc.Implicit = ToImplicitGrpc(flows.Implicit);
            else if (flows.Password != null) grpc.Password = ToPasswordGrpc(flows.Password);
            return grpc;
        }

        private static OAuthFlows FromGrpc(GrpcWire.OAuthFlows flows)
        {
            OAuthFlows model = new OAuthFlows();
            if (flows == null) return model;

            switch (flows.FlowCase)
            {
                case GrpcWire.OAuthFlows.FlowOneofCase.AuthorizationCode:
                    model.AuthorizationCode = FromAuthorizationCodeGrpc(flows.AuthorizationCode);
                    break;
                case GrpcWire.OAuthFlows.FlowOneofCase.ClientCredentials:
                    model.ClientCredentials = FromClientCredentialsGrpc(flows.ClientCredentials);
                    break;
                case GrpcWire.OAuthFlows.FlowOneofCase.DeviceCode:
                    model.DeviceCode = FromDeviceCodeGrpc(flows.DeviceCode);
                    break;
                case GrpcWire.OAuthFlows.FlowOneofCase.Implicit:
                    model.Implicit = FromImplicitGrpc(flows.Implicit);
                    break;
                case GrpcWire.OAuthFlows.FlowOneofCase.Password:
                    model.Password = FromPasswordGrpc(flows.Password);
                    break;
            }

            return model;
        }

        private static GrpcWire.AuthorizationCodeOAuthFlow ToAuthorizationCodeGrpc(OAuthFlow flow)
        {
            GrpcWire.AuthorizationCodeOAuthFlow grpc = new GrpcWire.AuthorizationCodeOAuthFlow
            {
                AuthorizationUrl = flow.AuthorizationUrl ?? string.Empty,
                TokenUrl = flow.TokenUrl ?? string.Empty,
                RefreshUrl = flow.RefreshUrl ?? string.Empty
            };
            grpc.Scopes.Add(flow.Scopes);
            return grpc;
        }

        private static OAuthFlow FromAuthorizationCodeGrpc(GrpcWire.AuthorizationCodeOAuthFlow flow)
        {
            return new OAuthFlow
            {
                AuthorizationUrl = EmptyToNull(flow.AuthorizationUrl),
                TokenUrl = EmptyToNull(flow.TokenUrl),
                RefreshUrl = EmptyToNull(flow.RefreshUrl),
                Scopes = flow.Scopes.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal)
            };
        }

        private static GrpcWire.ClientCredentialsOAuthFlow ToClientCredentialsGrpc(OAuthFlow flow)
        {
            GrpcWire.ClientCredentialsOAuthFlow grpc = new GrpcWire.ClientCredentialsOAuthFlow
            {
                TokenUrl = flow.TokenUrl ?? string.Empty,
                RefreshUrl = flow.RefreshUrl ?? string.Empty
            };
            grpc.Scopes.Add(flow.Scopes);
            return grpc;
        }

        private static OAuthFlow FromClientCredentialsGrpc(GrpcWire.ClientCredentialsOAuthFlow flow)
        {
            return new OAuthFlow
            {
                TokenUrl = EmptyToNull(flow.TokenUrl),
                RefreshUrl = EmptyToNull(flow.RefreshUrl),
                Scopes = flow.Scopes.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal)
            };
        }

        private static GrpcWire.DeviceCodeOAuthFlow ToDeviceCodeGrpc(OAuthFlow flow)
        {
            GrpcWire.DeviceCodeOAuthFlow grpc = new GrpcWire.DeviceCodeOAuthFlow
            {
                DeviceAuthorizationUrl = flow.AuthorizationUrl ?? string.Empty,
                TokenUrl = flow.TokenUrl ?? string.Empty,
                RefreshUrl = flow.RefreshUrl ?? string.Empty
            };
            grpc.Scopes.Add(flow.Scopes);
            return grpc;
        }

        private static OAuthFlow FromDeviceCodeGrpc(GrpcWire.DeviceCodeOAuthFlow flow)
        {
            return new OAuthFlow
            {
                AuthorizationUrl = EmptyToNull(flow.DeviceAuthorizationUrl),
                TokenUrl = EmptyToNull(flow.TokenUrl),
                RefreshUrl = EmptyToNull(flow.RefreshUrl),
                Scopes = flow.Scopes.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal)
            };
        }

        private static GrpcWire.ImplicitOAuthFlow ToImplicitGrpc(OAuthFlow flow)
        {
            GrpcWire.ImplicitOAuthFlow grpc = new GrpcWire.ImplicitOAuthFlow
            {
                AuthorizationUrl = flow.AuthorizationUrl ?? string.Empty,
                RefreshUrl = flow.RefreshUrl ?? string.Empty
            };
            grpc.Scopes.Add(flow.Scopes);
            return grpc;
        }

        private static OAuthFlow FromImplicitGrpc(GrpcWire.ImplicitOAuthFlow flow)
        {
            return new OAuthFlow
            {
                AuthorizationUrl = EmptyToNull(flow.AuthorizationUrl),
                RefreshUrl = EmptyToNull(flow.RefreshUrl),
                Scopes = flow.Scopes.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal)
            };
        }

        private static GrpcWire.PasswordOAuthFlow ToPasswordGrpc(OAuthFlow flow)
        {
            GrpcWire.PasswordOAuthFlow grpc = new GrpcWire.PasswordOAuthFlow
            {
                TokenUrl = flow.TokenUrl ?? string.Empty,
                RefreshUrl = flow.RefreshUrl ?? string.Empty
            };
            grpc.Scopes.Add(flow.Scopes);
            return grpc;
        }

        private static OAuthFlow FromPasswordGrpc(GrpcWire.PasswordOAuthFlow flow)
        {
            return new OAuthFlow
            {
                TokenUrl = EmptyToNull(flow.TokenUrl),
                RefreshUrl = EmptyToNull(flow.RefreshUrl),
                Scopes = flow.Scopes.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal)
            };
        }
    }
}
