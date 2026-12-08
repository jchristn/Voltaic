namespace Voltaic.Mcp
{
    using Voltaic.Core;
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;

    public partial class McpHttpServer
    {
        /// <summary>
        /// Resolves the protocol version of a POST and, when it resolves to the stateless (2026-07-28) era,
        /// serves it through <see cref="HandleStatelessPostAsync"/>. Both the MCP endpoint and the JSON-RPC
        /// endpoint call this, because <c>server/discover</c> advertises the stateless revision on both, so a
        /// client that chose it must get stateless results wherever it sends requests. Returns true when a
        /// response was written, including a version-resolution error; false when the request belongs to
        /// the handshake era and the caller should continue.
        /// </summary>
        private async Task<bool> TryHandleStatelessPostAsync(
            HttpListenerContext context,
            JsonRpcRequest? incomingRequest,
            string requestBody,
            CancellationToken token)
        {
            ExtractStatelessSignals(requestBody, out string? bodyName, out string? metaProtocolVersion);

            McpResolvedVersion resolved;
            try
            {
                resolved = McpVersionResolver.Resolve(
                    context.Request.Headers[McpProtocol.ProtocolVersionHeader],
                    metaProtocolVersion,
                    incomingRequest?.Method,
                    !String.IsNullOrEmpty(context.Request.Headers[McpProtocol.LegacySessionIdHeader]),
                    !String.IsNullOrEmpty(context.Request.Headers[McpProtocol.MethodHeader]) || !String.IsNullOrEmpty(context.Request.Headers[McpProtocol.NameHeader]));
            }
            catch (McpProtocolException resolveError)
            {
                // The supported list must name only versions this server accepts (the handshake cap applies).
                McpProtocolException reported = resolveError.Code == -32022
                    ? McpProtocolException.UnsupportedProtocolVersion(metaProtocolVersion ?? context.Request.Headers[McpProtocol.ProtocolVersionHeader] ?? String.Empty, _Endpoint.SupportedVersions())
                    : resolveError;
                await WriteJsonRpcErrorAsync(context, 400, RequestIdOf(incomingRequest), reported, token).ConfigureAwait(false);
                return true;
            }

            // initialize is a handshake-era request by definition: stateless-era revisions define no
            // initialize and no sessions. It always takes the handshake path, where negotiation is capped
            // at MaximumHandshakeProtocolVersion, even when a stateless-era version header accompanies it.
            bool isHandshakeRequest = incomingRequest != null && StringComparer.Ordinal.Equals(incomingRequest.Method, "initialize");

            if (resolved.Era == McpProtocolEra.Stateless && !isHandshakeRequest)
            {
                await HandleStatelessPostAsync(context, incomingRequest, requestBody, bodyName, metaProtocolVersion, resolved.Version, token).ConfigureAwait(false);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Handles a POST to the MCP endpoint that resolved to the stateless (2026-07-28) era.
        /// Validates the required routing headers, dispatches through the shared registry without
        /// creating or echoing a session, and returns a single JSON response (or 202 for a
        /// notification). An unknown method returns HTTP 404 with a JSON-RPC method-not-found error.
        /// </summary>
        private async Task HandleStatelessPostAsync(
            HttpListenerContext context,
            JsonRpcRequest? incomingRequest,
            string requestBody,
            string? bodyName,
            string? metaProtocolVersion,
            string protocolVersion,
            CancellationToken token)
        {
            string? bodyMethod = incomingRequest?.Method;

            // A body that is not JSON is a parse error.
            try
            {
                using (JsonDocument.Parse(requestBody, JsonLimits.Document))
                {
                }
            }
            catch (JsonException)
            {
                await WriteJsonRpcErrorAsync(context, 400, null, new McpProtocolException(-32700, "Parse error"), token).ConfigureAwait(false);
                return;
            }

            // The body must be a single JSON-RPC request or notification: 2026-07-28 has no batches, and clients must
            // not send responses.
            if (IsBatchBody(requestBody))
            {
                await WriteJsonRpcErrorAsync(context, 400, null, new McpProtocolException(-32600, $"Invalid Request: protocol version {protocolVersion} does not allow JSON-RPC batches."), token).ConfigureAwait(false);
                return;
            }

            if (String.IsNullOrEmpty(bodyMethod))
            {
                await WriteJsonRpcErrorAsync(context, 400, RequestIdOf(incomingRequest), new McpProtocolException(-32600, $"Invalid Request: the body must be a single JSON-RPC request or notification; clients must not send responses in protocol version {protocolVersion}."), token).ConfigureAwait(false);
                return;
            }

            // The 2026-07-28 revision defines no header requirements for notification POSTs, so the routing
            // header checks below apply to requests only. A header that is present must still agree with the
            // body (the version resolver has already rejected a version mismatch).
            bool isNotification = incomingRequest != null && incomingRequest.Id == null;

            string? protocolHeader = context.Request.Headers[McpProtocol.ProtocolVersionHeader];
            if (!isNotification && String.IsNullOrWhiteSpace(protocolHeader))
            {
                await WriteJsonRpcErrorAsync(context, 400, incomingRequest?.Id,
                    McpProtocolException.HeaderMismatch($"Missing required {McpProtocol.ProtocolVersionHeader} header."), token).ConfigureAwait(false);
                return;
            }

            // params._meta must carry protocolVersion and clientCapabilities; a request missing either is malformed
            // (-32602 with 400). Notifications are exempt: this revision defines no rules for their _meta.
            if (incomingRequest != null && incomingRequest.Id != null && String.IsNullOrWhiteSpace(metaProtocolVersion))
            {
                await WriteJsonRpcErrorAsync(context, 400, incomingRequest.Id,
                    McpProtocolException.InvalidParams($"params._meta[\"{McpProtocol.MetaProtocolVersionKey}\"] is required."), token).ConfigureAwait(false);
                return;
            }

            if (incomingRequest != null && incomingRequest.Id != null)
            {
                McpProtocolException? metaError = McpMessageProcessor.CheckStatelessMeta(requestBody);
                if (metaError != null)
                {
                    await WriteJsonRpcErrorAsync(context, 400, incomingRequest.Id, metaError, token).ConfigureAwait(false);
                    return;
                }
            }

            string? methodHeader = context.Request.Headers[McpProtocol.MethodHeader];
            if (!isNotification && String.IsNullOrWhiteSpace(methodHeader))
            {
                await WriteJsonRpcErrorAsync(context, 400, incomingRequest?.Id,
                    McpProtocolException.HeaderMismatch($"Missing required {McpProtocol.MethodHeader} header."), token).ConfigureAwait(false);
                return;
            }

            if (!String.IsNullOrWhiteSpace(methodHeader) && !StringComparer.Ordinal.Equals(methodHeader, bodyMethod))
            {
                await WriteJsonRpcErrorAsync(context, 400, incomingRequest?.Id,
                    McpProtocolException.HeaderMismatch($"{McpProtocol.MethodHeader} header value '{methodHeader}' does not match body method '{bodyMethod}'."), token).ConfigureAwait(false);
                return;
            }

            if (!isNotification && RequiresMcpName(bodyMethod))
            {
                string? rawNameHeader = context.Request.Headers[McpProtocol.NameHeader];
                if (rawNameHeader != null && !McpHeaderParameters.TryDecode(rawNameHeader, out string _))
                {
                    await WriteJsonRpcErrorAsync(context, 400, incomingRequest?.Id,
                        McpProtocolException.HeaderMismatch($"{McpProtocol.NameHeader} header contains characters that are not allowed in a header value, or an invalid Base64 value."), token).ConfigureAwait(false);
                    return;
                }

                string? nameHeader = DecodeMcpNameHeader(rawNameHeader);
                if (String.IsNullOrWhiteSpace(nameHeader))
                {
                    await WriteJsonRpcErrorAsync(context, 400, incomingRequest?.Id,
                        McpProtocolException.HeaderMismatch($"Missing required {McpProtocol.NameHeader} header for '{bodyMethod}'."), token).ConfigureAwait(false);
                    return;
                }

                if (!StringComparer.Ordinal.Equals(nameHeader, bodyName))
                {
                    await WriteJsonRpcErrorAsync(context, 400, incomingRequest?.Id,
                        McpProtocolException.HeaderMismatch($"{McpProtocol.NameHeader} header value '{nameHeader}' does not match body value '{bodyName}'."), token).ConfigureAwait(false);
                    return;
                }
            }

            // Tool parameters annotated with x-mcp-header must be mirrored in matching Mcp-Param-{Name} headers.
            if (!isNotification && StringComparer.Ordinal.Equals(bodyMethod, "tools/call") && !String.IsNullOrEmpty(bodyName))
            {
                McpProtocolException? paramError = ValidateParamHeaders(context, bodyName!, requestBody);
                if (paramError != null)
                {
                    await WriteJsonRpcErrorAsync(context, 400, incomingRequest?.Id, paramError, token).ConfigureAwait(false);
                    return;
                }
            }

            LogMessage($"Stateless MCP request: {requestBody}");

            // Every stateless request runs on its own state: no session, nothing inferred from earlier requests.
            ClientConnection connection = CreateProvisionalConnection(requireInitialize: false);
            StateOf(connection).RateLimitKey = RateLimitClientFor(context);
            try
            {
                await DispatchSingleAsync(context, requestBody, connection, false, false, protocolVersion, token).ConfigureAwait(false);
            }
            finally
            {
                connection.Dispose();
            }
        }

        // Checks the Mcp-Param-{Name} headers of a tools/call against the arguments (2026-07-28). A value in the body
        // needs a header with the same value (after decoding the Base64 sentinel); a header needs a body value; a
        // header with characters a header value may not carry is rejected. Returns the error, or null when valid.
        private McpProtocolException? ValidateParamHeaders(HttpListenerContext context, string toolName, string requestBody)
        {
            List<McpHeaderParameter>? parameters = _Endpoint.GetToolHeaderParameters(toolName);
            if (parameters == null || parameters.Count == 0) return null;

            JsonElement arguments = default;
            bool hasArguments = false;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(requestBody, JsonLimits.Document))
                {
                    if (document.RootElement.ValueKind == JsonValueKind.Object
                        && document.RootElement.TryGetProperty("params", out JsonElement parameterObject)
                        && parameterObject.ValueKind == JsonValueKind.Object
                        && parameterObject.TryGetProperty("arguments", out JsonElement argumentObject))
                    {
                        arguments = argumentObject.Clone();
                        hasArguments = true;
                    }
                }
            }
            catch (JsonException)
            {
                return null;
            }

            foreach (McpHeaderParameter parameter in parameters)
            {
                string path = String.Join(".", parameter.Path);
                string? header = context.Request.Headers[parameter.HeaderName];
                bool hasValue = McpHeaderParameters.TryGetValue(hasArguments ? arguments : default, parameter.Path, out JsonElement value) && hasArguments;

                // The header must match the body whatever the value's type (a client mirrors it as its own type); an
                // object or array cannot be mirrored at all, so the request cannot carry a matching header.
                string matchType = parameter.Type;
                if (hasValue && !McpHeaderParameters.HasDeclaredType(value, parameter.Type))
                {
                    string? actual = McpHeaderParameters.ActualType(value);
                    if (actual == null)
                    {
                        return McpProtocolException.HeaderMismatch($"Argument '{path}' is an object or array, which cannot be mirrored in the {parameter.HeaderName} header.");
                    }

                    matchType = actual;
                }

                if (hasValue && matchType == "integer" && !McpHeaderParameters.IsSafeInteger(value))
                {
                    return McpProtocolException.HeaderMismatch($"Argument '{path}' is outside the JavaScript safe integer range, so it cannot be mirrored in {parameter.HeaderName}.");
                }

                if (header == null)
                {
                    if (hasValue) return McpProtocolException.HeaderMismatch($"Missing required {parameter.HeaderName} header for argument '{path}'.");
                    continue;
                }

                if (!McpHeaderParameters.TryDecode(header, out string decoded))
                {
                    return McpProtocolException.HeaderMismatch($"{parameter.HeaderName} header contains characters that are not allowed in a header value, or an invalid Base64 value.");
                }

                if (!hasValue)
                {
                    return McpProtocolException.HeaderMismatch($"{parameter.HeaderName} header is present but the request has no value for argument '{path}'.");
                }

                if (!McpHeaderParameters.Matches(decoded, value, matchType))
                {
                    return McpProtocolException.HeaderMismatch($"Header mismatch: {parameter.HeaderName} header value does not match the body value of argument '{path}'.");
                }
            }

            return null;
        }

        private static bool RequiresMcpName(string? method)
        {
            return StringComparer.Ordinal.Equals(method, "tools/call")
                || StringComparer.Ordinal.Equals(method, "resources/read")
                || StringComparer.Ordinal.Equals(method, "prompts/get");
        }

        private static string? DecodeMcpNameHeader(string? value)
        {
            if (String.IsNullOrEmpty(value)) return value;
            return McpHeaderParameters.TryDecode(value, out string decoded) ? decoded : null;
        }

        private static void ExtractStatelessSignals(string requestBody, out string? name, out string? protocolVersion)
        {
            name = null;
            protocolVersion = null;
            if (String.IsNullOrWhiteSpace(requestBody))
            {
                return;
            }

            try
            {
                using (JsonDocument document = JsonDocument.Parse(requestBody, JsonLimits.Document))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("params", out JsonElement parameters) || parameters.ValueKind != JsonValueKind.Object) return;

                    // The Mcp-Name source field depends on the method: params.uri for resources/read, params.name for
                    // tools/call and prompts/get. Other methods have none. Members of other types are simply absent.
                    string? method = root.TryGetProperty("method", out JsonElement methodElement) && methodElement.ValueKind == JsonValueKind.String ? methodElement.GetString() : null;
                    string? field = method switch
                    {
                        "resources/read" => "uri",
                        "tools/call" => "name",
                        "prompts/get" => "name",
                        _ => null
                    };
                    if (field != null && parameters.TryGetProperty(field, out JsonElement nameElement) && nameElement.ValueKind == JsonValueKind.String) name = nameElement.GetString();

                    if (parameters.TryGetProperty("_meta", out JsonElement meta) && meta.ValueKind == JsonValueKind.Object
                        && meta.TryGetProperty(McpProtocol.MetaProtocolVersionKey, out JsonElement version) && version.ValueKind == JsonValueKind.String)
                    {
                        protocolVersion = version.GetString();
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        private sealed class StatelessSignalEnvelope
        {
            [JsonPropertyName("method")]
            public string? Method { get; set; }

            [JsonPropertyName("params")]
            public StatelessSignalParams? Params { get; set; }
        }

        private sealed class StatelessSignalParams
        {
            [JsonPropertyName("name")]
            public string? Name { get; set; }

            [JsonPropertyName("uri")]
            public string? Uri { get; set; }

            [JsonPropertyName("_meta")]
            public StatelessSignalMeta? Meta { get; set; }
        }

        private sealed class StatelessSignalMeta
        {
            [JsonPropertyName(McpProtocol.MetaProtocolVersionKey)]
            public string? ProtocolVersion { get; set; }
        }
    }
}
