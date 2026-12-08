namespace Voltaic.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    internal sealed partial class McpEndpoint
    {
        public McpListResourcesResult ListResources(RpcParameters? args)
        {
            List<McpResource> resources;
            lock (_Lock)
            {
                resources = _Resources.Select(resource => resource.Resource).ToList();
            }

            Page<McpResource> page = PageItems(resources, GetCursor(args), resource => resource.Uri);
            return new McpListResourcesResult
            {
                Resources = page.Items,
                NextCursor = page.NextCursor,
                TtlMs = ListCacheTtlMs,
                CacheScope = ListCacheScope
            };
        }

        public McpListResourceTemplatesResult ListResourceTemplates(RpcParameters? args)
        {
            List<McpResourceTemplate> templates;
            lock (_Lock)
            {
                templates = _ResourceTemplates.Select(template => template.Template).ToList();
            }

            Page<McpResourceTemplate> page = PageItems(templates, GetCursor(args), template => template.UriTemplate);
            return new McpListResourceTemplatesResult
            {
                ResourceTemplates = page.Items,
                NextCursor = page.NextCursor,
                TtlMs = ListCacheTtlMs,
                CacheScope = ListCacheScope
            };
        }

        public async Task<object> ReadResourceAsync(RpcParameters? args, CancellationToken token)
        {
            McpUriParams? parameters = ParseParams<McpUriParams>(args);
            if (parameters == null || parameters.Uri == null)
            {
                throw McpProtocolException.InvalidParams("resources/read requires a uri parameter.");
            }

            if (String.IsNullOrWhiteSpace(parameters.Uri))
            {
                throw McpProtocolException.InvalidParams("resources/read uri must be a non-empty string.");
            }

            string uri = parameters.Uri;

            ResourceRegistration? resource;
            List<ResourceTemplateRegistration> templates;
            lock (_Lock)
            {
                resource = _Resources.FirstOrDefault(existing => StringComparer.Ordinal.Equals(existing.Resource.Uri, uri));
                templates = _ResourceTemplates.ToList();
            }

            if (resource != null)
            {
                return await resource.Handler(uri, token).ConfigureAwait(false);
            }

            foreach (ResourceTemplateRegistration template in templates)
            {
                if (template.Pattern.TryMatch(uri, out Dictionary<string, string> variables))
                {
                    return await template.Handler(uri, variables, token).ConfigureAwait(false);
                }
            }

            // Resource not found: -32002 through 2025-11-25, -32602 from 2026-07-28.
            string? version = McpRequestScope.Current?.ProtocolVersion;
            if (version != null && McpProtocol.GetVersionInfo(version)?.Era == McpProtocolEra.Stateless)
            {
                throw McpProtocolException.InvalidParams($"Resource '{uri}' was not found.", new Dictionary<string, object?> { { "uri", uri } });
            }

            throw new McpProtocolException(-32002, $"Resource '{uri}' was not found.", new Dictionary<string, object?> { { "uri", uri } });
        }

        public McpListPromptsResult ListPrompts(RpcParameters? args)
        {
            List<McpPrompt> prompts;
            lock (_Lock)
            {
                prompts = _Prompts.Select(prompt => prompt.Prompt).ToList();
            }

            Page<McpPrompt> page = PageItems(prompts, GetCursor(args), prompt => prompt.Name);
            return new McpListPromptsResult
            {
                Prompts = page.Items,
                NextCursor = page.NextCursor,
                TtlMs = ListCacheTtlMs,
                CacheScope = ListCacheScope
            };
        }

        public async Task<object> GetPromptAsync(RpcParameters? args, CancellationToken token)
        {
            McpNamedArgumentsParams? request = ParseParams<McpNamedArgumentsParams>(args);
            if (request == null || request.Name == null)
            {
                throw McpProtocolException.InvalidParams("prompts/get requires a name parameter.");
            }

            string promptName = request.Name;
            if (String.IsNullOrWhiteSpace(promptName))
            {
                throw McpProtocolException.InvalidParams("prompts/get name must be a non-empty string.");
            }

            RpcParameters? promptArguments;
            try
            {
                promptArguments = request.Arguments == null ? null : RpcParameters.FromObject(request.Arguments);
            }
            catch (Exception unreadable) when (unreadable is InvalidOperationException || unreadable is JsonException)
            {
                // A string with an unpaired surrogate is not valid Unicode text.
                throw McpProtocolException.InvalidParams("prompts/get arguments must be valid Unicode text.");
            }

            PromptRegistration? prompt;
            lock (_Lock)
            {
                prompt = _Prompts.FirstOrDefault(existing => StringComparer.Ordinal.Equals(existing.Prompt.Name, promptName));
            }

            if (prompt == null)
            {
                throw McpProtocolException.InvalidParams($"Prompt '{promptName}' was not found.");
            }

            NameServerSpan("prompts/get", prompt.Prompt.Name, VoltaicTelemetryNames.AttrPromptName);

            if (request.Arguments != null)
            {
                JsonElement provided;
                try
                {
                    provided = VoltaicJsonSerializer.SerializeToElement(request.Arguments);
                }
                catch (Exception unreadable) when (unreadable is InvalidOperationException || unreadable is JsonException)
                {
                    throw McpProtocolException.InvalidParams("prompts/get arguments must be valid Unicode text.");
                }

                if (provided.ValueKind != JsonValueKind.Object)
                {
                    throw McpProtocolException.InvalidParams("prompts/get arguments must be a JSON object.");
                }

                foreach (JsonProperty argument in provided.EnumerateObject())
                {
                    if (argument.Value.ValueKind != JsonValueKind.String)
                    {
                        throw McpProtocolException.InvalidParams($"Prompt argument '{argument.Name}' must be a string.");
                    }

                    try
                    {
                        argument.Value.GetString();
                    }
                    catch (InvalidOperationException)
                    {
                        throw McpProtocolException.InvalidParams($"Prompt argument '{argument.Name}' must be valid Unicode text.");
                    }
                }
            }

            ValidateRequiredPromptArguments(prompt.Prompt, promptArguments);
            return await prompt.Handler(promptArguments, token).ConfigureAwait(false);
        }

        public async Task<object> CompleteAsync(RpcParameters? args, CancellationToken token)
        {
            if (args == null || !args.HasValue)
            {
                throw McpProtocolException.InvalidParams("completion/complete requires params.");
            }

            McpCompleteRequest? request = ParseParams<McpCompleteRequest>(args);
            if (request == null)
            {
                throw McpProtocolException.InvalidParams("completion/complete params were invalid.");
            }

            ValidateCompletionRequest(request);
            if (!HasStringArgumentValue(args))
            {
                throw McpProtocolException.InvalidParams("completion/complete argument.value is required and must be a string.");
            }

            EnsureCompletionReferenceExists(request);

            // Completions are rate-limited per client (MCP completion utility): over the limit there are no suggestions.
            if (!_RateLimiter.TryAcquire(RateLimitClient(), "completions", RateLimits.CompletionsPerSecond))
            {
                return new McpCompleteResult();
            }

            string? referenceId = request.Ref.Type == "ref/prompt" ? request.Ref.Name : request.Ref.Uri;
            CompletionRegistration? provider;
            lock (_Lock)
            {
                provider = _CompletionProviders.FirstOrDefault(existing =>
                    StringComparer.Ordinal.Equals(existing.ReferenceType, request.Ref.Type) &&
                    StringComparer.Ordinal.Equals(existing.ReferenceId, referenceId) &&
                    StringComparer.Ordinal.Equals(existing.ArgumentName, request.Argument.Name))
                    ?? _CompletionProviders.FirstOrDefault(existing =>
                        StringComparer.Ordinal.Equals(existing.ReferenceType, request.Ref.Type) &&
                        StringComparer.Ordinal.Equals(existing.ReferenceId, referenceId) &&
                        existing.ArgumentName == null)
                    ?? _CompletionProviders.FirstOrDefault(existing =>
                        StringComparer.Ordinal.Equals(existing.ReferenceType, request.Ref.Type) &&
                        existing.ReferenceId == null &&
                        existing.ArgumentName == null);
            }

            if (provider == null)
            {
                return new McpCompleteResult();
            }

            McpCompleteResult result = await provider.Handler(request, token).ConfigureAwait(false);

            // At most 100 values may be returned; total and hasMore describe everything the provider found.
            int available = result.Completion.Values.Count;
            result.Completion.Values = result.Completion.Values.Take(100).ToList();
            if (result.Completion.Total == null)
            {
                result.Completion.Total = available;
            }

            if (result.Completion.HasMore == null)
            {
                result.Completion.HasMore = result.Completion.Total > result.Completion.Values.Count;
            }

            return result;
        }

        private static void ValidateResource(McpResource resource)
        {
            if (resource == null) throw new ArgumentNullException(nameof(resource));
            if (String.IsNullOrWhiteSpace(resource.Uri)) throw new ArgumentException("Resource must include a URI.", nameof(resource));
            if (String.IsNullOrWhiteSpace(resource.Name)) throw new ArgumentException("Resource must include a name.", nameof(resource));
        }

        private static void ValidateResourceTemplate(McpResourceTemplate template)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (String.IsNullOrWhiteSpace(template.UriTemplate)) throw new ArgumentException("Resource template must include a URI template.", nameof(template));
            if (String.IsNullOrWhiteSpace(template.Name)) throw new ArgumentException("Resource template must include a name.", nameof(template));
        }

        private static void ValidatePrompt(McpPrompt prompt)
        {
            if (prompt == null) throw new ArgumentNullException(nameof(prompt));
            if (String.IsNullOrWhiteSpace(prompt.Name)) throw new ArgumentException("Prompt must include a name.", nameof(prompt));
        }

        private static void ValidateRequiredPromptArguments(McpPrompt prompt, RpcParameters? arguments)
        {
            if (prompt.Arguments == null)
            {
                return;
            }

            JsonValueInfo provided = JsonValueInfo.Parse(arguments?.RawJson);
            foreach (McpPromptArgument argument in prompt.Arguments.Where(argument => argument.Required == true))
            {
                if (provided.Kind != McpJsonValueKind.Object || provided.Members == null || !provided.Members.ContainsKey(argument.Name))
                {
                    throw McpProtocolException.InvalidParams($"Prompt '{prompt.Name}' requires argument '{argument.Name}'.");
                }
            }
        }

        // Reads every string and property name, which throws InvalidOperationException for an unpaired UTF-16 surrogate.
        private static void EnsureValidText(JsonElement element, int depth)
        {
            if (depth > 256) return;
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    element.GetString();
                    break;
                case JsonValueKind.Object:
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        _ = property.Name;
                        EnsureValidText(property.Value, depth + 1);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (JsonElement item in element.EnumerateArray()) EnsureValidText(item, depth + 1);
                    break;
            }
        }

        // Reads typed params; a member of the wrong JSON type is invalid params (-32602), not an internal error.
        private static T? ParseParams<T>(RpcParameters? args) where T : class
        {
            if (args == null || !args.HasValue) return null;
            try
            {
                return args.Deserialize<T>();
            }
            catch (JsonException invalid)
            {
                // The serializer's message names .NET types and reader positions; report only the JSON path.
                throw McpProtocolException.InvalidParams(String.IsNullOrEmpty(invalid.Path)
                    ? "Invalid params: the params do not have the expected shape."
                    : $"Invalid params: the value at '{invalid.Path}' has the wrong type.");
            }
            catch (NotSupportedException)
            {
                throw McpProtocolException.InvalidParams("Invalid params: the params do not have the expected shape.");
            }
            catch (InvalidOperationException)
            {
                // A string with an unpaired UTF-16 surrogate is not valid Unicode text.
                throw McpProtocolException.InvalidParams("Invalid params: a string is not valid Unicode text.");
            }
        }

        // argument.value is required (the parsed model defaults it to an empty string, so the raw params decide).
        private static bool HasStringArgumentValue(RpcParameters args)
        {
            try
            {
                using (JsonDocument document = JsonDocument.Parse(args.RawJson ?? "{}"))
                {
                    JsonElement root = document.RootElement;
                    return root.ValueKind == JsonValueKind.Object
                        && root.TryGetProperty("argument", out JsonElement argument) && argument.ValueKind == JsonValueKind.Object
                        && argument.TryGetProperty("value", out JsonElement value) && value.ValueKind == JsonValueKind.String;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static void ValidateCompletionRequest(McpCompleteRequest request)
        {
            if (request.Ref == null || request.Argument == null)
            {
                throw McpProtocolException.InvalidParams("completion/complete requires ref and argument objects.");
            }

            if (String.IsNullOrWhiteSpace(request.Ref.Type))
            {
                throw McpProtocolException.InvalidParams("completion/complete ref.type is required.");
            }

            if (request.Ref.Type != "ref/prompt" && request.Ref.Type != "ref/resource")
            {
                throw McpProtocolException.InvalidParams($"Unsupported completion reference type '{request.Ref.Type}'.");
            }

            if (request.Ref.Type == "ref/prompt" && String.IsNullOrWhiteSpace(request.Ref.Name))
            {
                throw McpProtocolException.InvalidParams("Prompt completion references require ref.name.");
            }

            if (request.Ref.Type == "ref/resource" && String.IsNullOrWhiteSpace(request.Ref.Uri))
            {
                throw McpProtocolException.InvalidParams("Resource completion references require ref.uri.");
            }

            if (String.IsNullOrWhiteSpace(request.Argument.Name))
            {
                throw McpProtocolException.InvalidParams("completion/complete argument.name is required.");
            }
        }

        // completion/complete must name a prompt or resource (template) this server has (-32602 otherwise).
        private void EnsureCompletionReferenceExists(McpCompleteRequest request)
        {
            lock (_Lock)
            {
                if (request.Ref.Type == "ref/prompt")
                {
                    PromptRegistration? prompt = _Prompts.FirstOrDefault(existing => StringComparer.Ordinal.Equals(existing.Prompt.Name, request.Ref.Name));
                    if (prompt == null) throw McpProtocolException.InvalidParams($"Prompt '{request.Ref.Name}' was not found.");
                    return;
                }

                bool known = _Resources.Any(existing => StringComparer.Ordinal.Equals(existing.Resource.Uri, request.Ref.Uri))
                    || _ResourceTemplates.Any(existing => StringComparer.Ordinal.Equals(existing.Template.UriTemplate, request.Ref.Uri));
                if (!known) throw McpProtocolException.InvalidParams($"Resource or resource template '{request.Ref.Uri}' was not found.");
            }
        }
    }
}
