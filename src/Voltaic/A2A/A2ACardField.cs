namespace Voltaic.A2A
{
    using System.Collections.Generic;

    /// <summary>
    /// What <c>a2a.proto</c> says about one field of an Agent Card: how its value is shaped, and whether a default value is
    /// kept (required and <c>optional</c> fields) or left out of the canonical form.
    /// </summary>
    internal sealed class A2ACardField
    {
        private static readonly Dictionary<string, Dictionary<string, A2ACardField>> _Messages = Build();

        private A2ACardField(string defaultJson, bool isRequired, bool isOptional, string? message, bool isCollection)
        {
            DefaultJson = defaultJson;
            IsRequired = isRequired;
            KeepsDefault = isRequired || isOptional;
            Message = message;
            IsCollection = isCollection;
        }

        /// <summary>
        /// The canonical text of the field's default value.
        /// </summary>
        internal string DefaultJson { get; }

        internal bool IsRequired { get; }

        internal bool KeepsDefault { get; }

        /// <summary>
        /// The message type of the value, or of each item or map value, or null for scalars.
        /// </summary>
        internal string? Message { get; }

        /// <summary>
        /// Whether the field is a list or a map.
        /// </summary>
        internal bool IsCollection { get; }

        /// <summary>
        /// The fields of a message by JSON name.
        /// </summary>
        internal static Dictionary<string, A2ACardField> Of(string message)
        {
            return _Messages[message];
        }

        // "name" is a plain field, "name!" a required one, and "name?" an optional one. The type follows a colon: text (the
        // default), bool, list, map, raw (free-form JSON, which is never changed), list/Message, map/Message, or Message.
        private static Dictionary<string, Dictionary<string, A2ACardField>> Build()
        {
            Dictionary<string, Dictionary<string, A2ACardField>> messages = new Dictionary<string, Dictionary<string, A2ACardField>>();
            Add(messages, "AgentCard", "name! description! supportedInterfaces!:list/AgentInterface provider:AgentProvider version! documentationUrl? capabilities!:AgentCapabilities securitySchemes:map/SecurityScheme securityRequirements:list/SecurityRequirement defaultInputModes!:list defaultOutputModes!:list skills!:list/AgentSkill iconUrl?");
            Add(messages, "AgentInterface", "url! protocolBinding! tenant protocolVersion!");
            Add(messages, "AgentProvider", "url! organization!");
            Add(messages, "AgentCapabilities", "streaming?:bool pushNotifications?:bool extensions:list/AgentExtension extendedAgentCard?:bool");
            Add(messages, "AgentExtension", "uri description required:bool params:raw");
            Add(messages, "AgentSkill", "id! name! description! tags!:list examples:list inputModes:list outputModes:list securityRequirements:list/SecurityRequirement");
            Add(messages, "SecurityRequirement", "schemes:map/StringList");
            Add(messages, "StringList", "list:list");
            Add(messages, "SecurityScheme", "apiKeySecurityScheme:ApiKeySecurityScheme httpAuthSecurityScheme:HttpAuthSecurityScheme oauth2SecurityScheme:OAuth2SecurityScheme openIdConnectSecurityScheme:OpenIdConnectSecurityScheme mtlsSecurityScheme:MutualTlsSecurityScheme");
            Add(messages, "ApiKeySecurityScheme", "description location! name!");
            Add(messages, "HttpAuthSecurityScheme", "description scheme! bearerFormat");
            Add(messages, "OAuth2SecurityScheme", "description flows!:OAuthFlows oauth2MetadataUrl");
            Add(messages, "OpenIdConnectSecurityScheme", "description openIdConnectUrl!");
            Add(messages, "MutualTlsSecurityScheme", "description");
            Add(messages, "OAuthFlows", "authorizationCode:AuthorizationCodeOAuthFlow clientCredentials:ClientCredentialsOAuthFlow implicit:LegacyOAuthFlow password:LegacyOAuthFlow deviceCode:DeviceCodeOAuthFlow");
            Add(messages, "AuthorizationCodeOAuthFlow", "authorizationUrl! tokenUrl! refreshUrl scopes!:map pkceRequired:bool");
            Add(messages, "ClientCredentialsOAuthFlow", "tokenUrl! refreshUrl scopes!:map");
            Add(messages, "LegacyOAuthFlow", "authorizationUrl tokenUrl refreshUrl scopes:map");
            Add(messages, "DeviceCodeOAuthFlow", "deviceAuthorizationUrl! tokenUrl! refreshUrl scopes!:map");
            return messages;
        }

        private static void Add(Dictionary<string, Dictionary<string, A2ACardField>> messages, string message, string fields)
        {
            Dictionary<string, A2ACardField> result = new Dictionary<string, A2ACardField>();
            foreach (string field in fields.Split(' '))
            {
                string[] parts = field.Split(':');
                string[] type = (parts.Length > 1 ? parts[1] : "text").Split('/');
                bool isRequired = parts[0].EndsWith('!');
                bool isOptional = parts[0].EndsWith('?');
                string name = parts[0].TrimEnd('!', '?');
                result[name] = type[0] switch
                {
                    "text" => new A2ACardField("\"\"", isRequired, isOptional, null, false),
                    "bool" => new A2ACardField("false", isRequired, isOptional, null, false),
                    "list" => new A2ACardField("[]", isRequired, isOptional, type.Length > 1 ? type[1] : null, true),
                    "map" => new A2ACardField("{}", isRequired, isOptional, type.Length > 1 ? type[1] : null, true),

                    // A message field that is set is always kept, even when it is empty.
                    "raw" => new A2ACardField("{}", isRequired, true, null, false),
                    _ => new A2ACardField("{}", isRequired, true, type[0], false)
                };
            }

            messages[message] = result;
        }
    }
}
