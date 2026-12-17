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
        public McpListToolsResult ListTools(RpcParameters? args)
        {
            List<ToolDefinition> tools;
            lock (_Lock)
            {
                tools = _Tools.Select(tool => tool.Definition).ToList();
            }

            Page<ToolDefinition> page = PageItems(tools, GetCursor(args), tool => tool.Name);
            return new McpListToolsResult
            {
                Tools = page.Items,
                NextCursor = page.NextCursor,
                TtlMs = ListCacheTtlMs,
                CacheScope = ListCacheScope
            };
        }

        public async Task<object> CallToolAsync(RpcParameters? args, CancellationToken token)
        {
            McpToolCallTelemetry? telemetry = McpToolCallTelemetry.Begin();
            try
            {
                return await CallToolCoreAsync(args, telemetry, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException cancelled)
            {
                telemetry?.SetOutcome(VoltaicTelemetryNames.OutcomeCancelled, cancelled.GetType().Name);
                throw;
            }
            catch (Exception ex)
            {
                telemetry?.SetOutcome(telemetry.Outcome ?? McpToolCallTelemetry.OutcomeProtocolError, VoltaicInstruments.ErrorTypeOf(ex));
                throw;
            }
            finally
            {
                telemetry?.Finish();
            }
        }

        private async Task<object> CallToolCoreAsync(RpcParameters? args, McpToolCallTelemetry? telemetry, CancellationToken token)
        {
            if (args == null || !args.HasValue)
            {
                throw McpProtocolException.InvalidParams("tools/call requires params with a name.");
            }

            McpNamedArgumentsParams? call = ParseParams<McpNamedArgumentsParams>(args);
            if (call == null || call.Name == null)
            {
                throw McpProtocolException.InvalidParams("tools/call requires a name parameter.");
            }

            string toolName = call.Name;
            if (String.IsNullOrWhiteSpace(toolName))
            {
                throw McpProtocolException.InvalidParams("tools/call name must be a non-empty string.");
            }

            RpcParameters? toolArguments;
            try
            {
                JsonValueKind argumentsKind = call.Arguments is JsonElement argumentsElement ? argumentsElement.ValueKind : VoltaicJsonSerializer.SerializeToElement(call.Arguments).ValueKind;
                if (call.Arguments != null && argumentsKind != JsonValueKind.Object)
                {
                    throw McpProtocolException.InvalidParams("tools/call arguments must be a JSON object.");
                }

                toolArguments = call.Arguments == null ? null : RpcParameters.FromObject(call.Arguments);

                // Every string and property name must be valid Unicode text, also where the schema does not look.
                if (call.Arguments is JsonElement provided) EnsureValidText(provided, 0);
            }
            catch (Exception unreadable) when (unreadable is InvalidOperationException || unreadable is JsonException)
            {
                // A string with an unpaired UTF-16 surrogate is not valid Unicode (I-JSON forbids it) and cannot be
                // processed as text: an input validation error, reported as a tool execution error.
                McpToolCallResult invalidText = McpToolCallResult.FromText($"Tool '{toolName}' arguments contain a string with an unpaired UTF-16 surrogate, which is not valid Unicode.");
                invalidText.IsError = true;
                telemetry?.SetOutcome(McpToolCallTelemetry.OutcomeInvalidArguments);
                return invalidText;
            }

            ToolRegistration? tool;
            lock (_Lock)
            {
                tool = _Tools.FirstOrDefault(existing => StringComparer.Ordinal.Equals(existing.Definition.Name, toolName));
            }

            if (tool == null)
            {
                return await CallUnknownToolAsync(toolName, toolArguments, telemetry, token).ConfigureAwait(false);
            }

            telemetry?.SetTool(tool.Definition.Name);

            // Tool invocations are rate-limited per client (MCP security considerations); the model can back off.
            McpToolCallResult? limited = TryAcquireToolCall(toolName, telemetry);
            if (limited != null) return limited;

            // Input validation failures are tool execution errors, not protocol errors: the MCP specification
            // (2025-11-25 and later) reports them as a result with isError true so the model can read the message
            // and retry with corrected arguments. The handler is not run.
            using (VoltaicOperation? stage = telemetry?.StartStage("validate_input"))
            {
                try
                {
                    McpSchemaValidator.Validate(tool.Definition.InputSchema, toolArguments?.RawJson, $"Tool '{toolName}' arguments");
                    VoltaicInstruments.SchemaValidation("input", true);
                }
                catch (McpProtocolException validationError)
                {
                    VoltaicInstruments.SchemaValidation("input", false);
                    stage?.SetError(VoltaicInstruments.CodeLabel(validationError.Code), McpToolCallTelemetry.OutcomeInvalidArguments);
                    McpToolCallResult invalid = McpToolCallResult.FromText(validationError.Message);
                    invalid.IsError = true;
                    telemetry?.SetOutcome(McpToolCallTelemetry.OutcomeInvalidArguments);
                    return invalid;
                }
            }

            // Make the MRTR retry state (inputResponses, requestState) available to the handler. inputResponses exists
            // only in 2026-07-28; the handler sees the validated responses it can recognize.
            object result;
            string? statelessVersion = McpRequestProtocol.StatelessVersion;
            Dictionary<string, JsonElement>? inputResponses = statelessVersion != null ? FilterInputResponses(call.InputResponses) : null;
            using (McpToolCallContext.Push(new McpToolCallContext(toolName, inputResponses, call.RequestState, statelessVersion != null, McpRequestScope.Current)))
            using (VoltaicOperation? stage = telemetry?.StartStage("execute"))
            {
                try
                {
                    result = await tool.Handler(toolArguments, token).ConfigureAwait(false);
                }
                catch (McpProtocolException protocolError)
                {
                    // A handler that throws a protocol exception asks for a JSON-RPC error explicitly.
                    stage?.Fail(protocolError);
                    throw;
                }
                catch (OperationCanceledException cancelled) when (token.IsCancellationRequested)
                {
                    stage?.Fail(cancelled);
                    throw;
                }
                catch (Exception handlerError)
                {
                    return FailedToolCall(toolName, handlerError, stage, telemetry);
                }
            }

            // input_required exists only in the stateless revision. A handshake-era client would reject it as an
            // invalid tool result, so report it as a tool execution error the model can read instead.
            if (result is McpInputRequiredResult && statelessVersion == null)
            {
                McpToolCallResult unsupported = McpToolCallResult.FromText(
                    $"Tool '{toolName}' needs additional input from the user, which requires MCP protocol version {McpProtocol.ProtocolVersion20260728} or later; this request used an earlier protocol version.");
                unsupported.IsError = true;
                telemetry?.SetOutcome(McpToolCallTelemetry.OutcomeToolError);
                return unsupported;
            }

            // Multi Round-Trip Requests: a handler may return an input-required result to ask the
            // client for more information. It flows through unchanged rather than being wrapped as
            // a tool result.
            if (result is McpInputRequiredResult inputRequired)
            {
                telemetry?.SetOutcome(McpToolCallTelemetry.OutcomeInputRequired);
                ValidateInputRequired(toolName, inputRequired);
                return inputRequired;
            }

            if (result is McpToolCallResult toolCallResult)
            {
                if (toolCallResult.IsError == true) telemetry?.SetOutcome(McpToolCallTelemetry.OutcomeToolError);

                // A tool with an output schema must return structured content that conforms to it (except on errors).
                if (tool.Definition.OutputSchema != null && toolCallResult.StructuredContent == null && toolCallResult.IsError != true)
                {
                    telemetry?.SetOutcome(McpToolCallTelemetry.OutcomeInvalidOutput);
                    throw new McpProtocolException(-32603, $"Tool '{toolName}' declares an output schema but returned no structured content.");
                }

                if (tool.Definition.OutputSchema != null && toolCallResult.StructuredContent != null)
                {
                    ValidateOutputStage(tool.Definition.OutputSchema, toolCallResult.StructuredContent, $"Tool '{toolName}' structured output", statelessVersion, toolName, telemetry);
                }

                return toolCallResult;
            }

            if (tool.Definition.OutputSchema != null)
            {
                ValidateOutputStage(tool.Definition.OutputSchema, result, $"Tool '{toolName}' output", statelessVersion, toolName, telemetry);
                return McpToolCallResult.FromStructured(result);
            }

            if (result is string text)
            {
                return McpToolCallResult.FromText(text);
            }

            return McpToolCallResult.FromText(VoltaicJsonSerializer.Serialize(result));
        }

        // A tools/call for a name that is not registered: the host's handler may answer it; otherwise it is the -32602
        // error MCP defines. The name came from the client, so telemetry keeps the _OTHER tool label.
        private async Task<object> CallUnknownToolAsync(string toolName, RpcParameters? toolArguments, McpToolCallTelemetry? telemetry, CancellationToken token)
        {
            Func<McpUnknownToolCall, CancellationToken, Task<McpToolCallResult?>>? handler = UnknownToolHandler;
            McpToolCallResult? result = null;
            if (handler != null)
            {
                McpToolCallResult? limited = TryAcquireToolCall(toolName, telemetry);
                if (limited != null) return limited;

                McpUnknownToolCall call = new McpUnknownToolCall(toolName)
                {
                    Arguments = toolArguments,
                    ProtocolVersion = McpRequestScope.Current?.ProtocolVersion,
                    Caller = RpcCallContext.Current
                };

                telemetry?.SetOutcome(McpToolCallTelemetry.OutcomeUnknownTool);
                using (McpToolCallContext.Push(new McpToolCallContext(toolName, null, null, false, McpRequestScope.Current)))
                using (VoltaicOperation? stage = telemetry?.StartStage("execute"))
                {
                    try
                    {
                        result = await handler(call, token).ConfigureAwait(false);
                    }
                    catch (McpProtocolException protocolError)
                    {
                        stage?.Fail(protocolError);
                        throw;
                    }
                    catch (OperationCanceledException cancelled) when (token.IsCancellationRequested)
                    {
                        stage?.Fail(cancelled);
                        throw;
                    }
                    catch (Exception handlerError)
                    {
                        return FailedToolCall(toolName, handlerError, stage, telemetry);
                    }
                }
            }

            telemetry?.SetOutcome(McpToolCallTelemetry.OutcomeUnknownTool);
            return result ?? throw McpProtocolException.InvalidParams($"Tool '{toolName}' was not found.");
        }

        // Takes a tool-call permit for the client, or returns the result that tells the model to back off.
        private McpToolCallResult? TryAcquireToolCall(string toolName, McpToolCallTelemetry? telemetry)
        {
            if (_RateLimiter.TryAcquire(RateLimitClient(), "tools", RateLimits.ToolCallsPerSecond)) return null;
            McpToolCallResult limited = McpToolCallResult.FromText($"Tool '{toolName}' was not run: the rate limit of {RateLimits.ToolCallsPerSecond} tool calls per second was exceeded. Try again shortly.");
            limited.IsError = true;
            telemetry?.SetOutcome(McpToolCallTelemetry.OutcomeRateLimited);
            return limited;
        }

        // API failures and business-logic errors are tool execution errors (MCP 2025-06-18 and later): a result with
        // isError true carries the message to the model so it can react, instead of a JSON-RPC protocol error the client
        // may not show to the model.
        private McpToolCallResult FailedToolCall(string toolName, Exception handlerError, VoltaicOperation? stage, McpToolCallTelemetry? telemetry)
        {
            stage?.Fail(handlerError);
            telemetry?.SetOutcome(McpToolCallTelemetry.OutcomeHandlerException, VoltaicInstruments.ErrorTypeOf(handlerError));
            McpToolCallResult failed = McpToolCallResult.FromText(FormatToolError(toolName, handlerError, IncludeToolExceptionMessages, ErrorLog));
            failed.IsError = true;
            return failed;
        }

        // Handshake-era sessions see a typeless object-only output schema as "type": "object" (McpVersionCompatibility),
        // so the structured content they receive must be an object; anything else would break the advertised schema.
        private static void RequireObjectForHandshake(object outputSchema, object structuredContent, string? statelessVersion, string toolName)
        {
            if (statelessVersion != null || !McpVersionCompatibility.IsObjectOnlyBeforeStateless(outputSchema)) return;

            // Revisions before 2025-06-18 receive neither the output schema nor structured content.
            string? negotiated = McpRequestScope.Current?.ProtocolVersion;
            if (negotiated != null && String.CompareOrdinal(negotiated, McpProtocol.ProtocolVersion20250618) < 0) return;
            JsonElement value = structuredContent is JsonElement element ? element : VoltaicJsonSerializer.SerializeToElement(structuredContent);
            if (value.ValueKind != JsonValueKind.Object)
            {
                throw new McpProtocolException(-32603, $"Tool '{toolName}' structured output must be an object on protocol versions before {McpProtocol.ProtocolVersion20260728}, where its output schema is advertised with \"type\": \"object\".");
            }
        }

        // Names the enclosing Voltaic server span after the registered target, as in "prompts/get summarize".
        private static void NameServerSpan(string method, string target, string attribute)
        {
            System.Diagnostics.Activity? current = System.Diagnostics.Activity.Current;
            if (current == null || current.Source != VoltaicInstruments.Source || current.OperationName != method || target.Length > 128) return;
            try
            {
                current.DisplayName = method + " " + target;
                if (current.IsAllDataRequested) current.SetTag(attribute, target);
            }
            catch (Exception)
            {
                // Best-effort.
            }
        }

        // The validate_output stage of a tool call: the output schema check and the handshake-era object rule.
        private static void ValidateOutputStage(object outputSchema, object value, string context, string? statelessVersion, string toolName, McpToolCallTelemetry? telemetry)
        {
            using (VoltaicOperation? stage = telemetry?.StartStage("validate_output"))
            {
                try
                {
                    ValidateOutput(outputSchema, value, context);
                    RequireObjectForHandshake(outputSchema, value, statelessVersion, toolName);
                    VoltaicInstruments.SchemaValidation("output", true);
                }
                catch (McpProtocolException invalid)
                {
                    VoltaicInstruments.SchemaValidation("output", false);
                    stage?.Fail(invalid);
                    telemetry?.SetOutcome(McpToolCallTelemetry.OutcomeInvalidOutput);
                    throw;
                }
            }
        }

        // A result that violates the tool's own output schema is a server fault, reported as an internal error.
        private static void ValidateOutput(object outputSchema, object value, string context)
        {
            try
            {
                McpSchemaValidator.Validate(outputSchema, VoltaicJsonSerializer.Serialize(value), context);
            }
            catch (McpProtocolException invalid)
            {
                throw new McpProtocolException(-32603, invalid.Message);
            }
        }

        // An input-required result (2026-07-28) must carry inputRequests or requestState, may ask only for elicitation,
        // sampling, or roots, and may ask only for what the client declared (else -32021, MissingRequiredClientCapability).
        private static void ValidateInputRequired(string toolName, McpInputRequiredResult result)
        {
            bool hasRequests = result.InputRequests != null && result.InputRequests.Count > 0;
            if (!hasRequests && String.IsNullOrEmpty(result.RequestState))
            {
                throw new McpProtocolException(-32603, $"Tool '{toolName}' returned an input-required result with neither inputRequests nor requestState.");
            }

            if (!hasRequests) return;

            JsonElement? declared = McpRequestScope.Current?.ClientCapabilities;
            Dictionary<string, object> missing = new Dictionary<string, object>(StringComparer.Ordinal);
            List<string> missingPaths = new List<string>();
            foreach (KeyValuePair<string, McpInputRequest> entry in result.InputRequests!)
            {
                List<string>? paths = RequiredCapabilityPaths(entry.Value, declared);
                if (paths == null)
                {
                    throw new McpProtocolException(-32603, $"Tool '{toolName}' requested input with unsupported method '{entry.Value.Method}' or elicitation mode; only elicitation/create (form or url mode), sampling/createMessage, and roots/list are allowed.");
                }

                foreach (string path in paths)
                {
                    if (McpClientCapabilityPath.IsDeclared(declared, path) || missingPaths.Contains(path)) continue;
                    missingPaths.Add(path);

                    // requiredCapabilities mirrors the ClientCapabilities shape, for example {"elicitation":{"url":{}}}.
                    Dictionary<string, object> level = missing;
                    foreach (string segment in path.Split('.'))
                    {
                        if (!level.TryGetValue(segment, out object? child) || child is not Dictionary<string, object> next)
                        {
                            next = new Dictionary<string, object>(StringComparer.Ordinal);
                            level[segment] = next;
                        }

                        level = next;
                    }
                }
            }

            if (missing.Count > 0)
            {
                throw McpProtocolException.MissingRequiredClientCapability(
                    $"Tool '{toolName}' needs the client capabilities {String.Join(", ", missingPaths)}, which the request did not declare.",
                    missing);
            }
        }

        // The client capabilities an input request needs, as dotted paths: elicitation.url for URL-mode elicitation,
        // elicitation.form for form mode when the client lists modes (an empty elicitation object means form only),
        // sampling.tools for sampling that offers tools and sampling.context for sampling that asks to include context,
        // else the method's capability. Null for other methods and for an elicitation mode other than form or url.
        private static List<string>? RequiredCapabilityPaths(McpInputRequest request, JsonElement? declared)
        {
            JsonElement parameters = request.Params == null ? default : (request.Params is JsonElement element ? element : VoltaicJsonSerializer.SerializeToElement(request.Params));
            bool hasParams = parameters.ValueKind == JsonValueKind.Object;
            switch (request.Method)
            {
                case "elicitation/create":
                    string mode = hasParams && parameters.TryGetProperty("mode", out JsonElement modeElement) && modeElement.ValueKind == JsonValueKind.String
                        ? modeElement.GetString() ?? "form"
                        : "form";
                    if (mode == "url") return new List<string> { "elicitation.url" };
                    // Elicitation has two modes; any other is a malformed request the server built, not a capability.
                    if (mode != "form") return null;
                    bool listsModes = declared.HasValue && declared.Value.ValueKind == JsonValueKind.Object
                        && declared.Value.TryGetProperty("elicitation", out JsonElement elicitation)
                        && elicitation.ValueKind == JsonValueKind.Object && elicitation.EnumerateObject().Any();
                    return new List<string> { listsModes ? "elicitation.form" : "elicitation" };
                case "sampling/createMessage":
                    List<string> sampling = new List<string> { "sampling" };
                    bool offersTools = hasParams && parameters.TryGetProperty("tools", out JsonElement tools) && tools.ValueKind == JsonValueKind.Array && tools.GetArrayLength() > 0;
                    if (offersTools) sampling.Add("sampling.tools");
                    bool includesContext = hasParams && parameters.TryGetProperty("includeContext", out JsonElement context) && context.ValueKind == JsonValueKind.String
                        && (context.GetString() == "thisServer" || context.GetString() == "allServers");
                    if (includesContext) sampling.Add("sampling.context");
                    return sampling;
                case "roots/list":
                    return new List<string> { "roots" };
                default:
                    return null;
            }
        }

        // Tool outputs must be sanitized (MCP security considerations): only McpToolException messages, which the
        // handler wrote for the model, are shown unless IncludeToolExceptionMessages is set. Details go to the log.
        private static string FormatToolError(string toolName, Exception error, bool includeMessages, Action<string>? log)
        {
            if (log != null)
            {
                try
                {
                    log($"Tool '{toolName}' threw {error.GetType().FullName}: {error.Message}");
                }
                catch
                {
                }
            }

            if (error is McpToolException) return error.Message;
            if (!includeMessages) return $"Tool '{toolName}' failed because of an internal error.";

            string message = String.IsNullOrWhiteSpace(error.Message) ? error.GetType().Name : error.Message;
            return $"Tool '{toolName}' failed: {message}";
        }

        private static void ValidateToolDefinition(ToolDefinition definition)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (String.IsNullOrWhiteSpace(definition.Name)) throw new ArgumentException("Tool definition must include a name.", nameof(definition));
            if (String.IsNullOrWhiteSpace(definition.Description)) throw new ArgumentException("Tool definition must include a description.", nameof(definition));
            if (definition.InputSchema == null) throw new ArgumentException("Tool definition must include an input schema.", nameof(definition));
            if (!_ToolNamePattern.IsMatch(definition.Name))
            {
                throw new ArgumentException($"Tool name '{definition.Name}' is invalid: tool names must be 1 to 128 characters of A-Z, a-z, 0-9, underscore, hyphen, and dot.", nameof(definition));
            }

            // An invalid x-mcp-header annotation makes the whole definition invalid (clients must drop the tool).
            try
            {
                McpHeaderParameters.Extract(definition.InputSchema);
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException($"Tool '{definition.Name}' input schema: {ex.Message}", nameof(definition), ex);
            }
        }

        // Tool input and output schemas must describe JSON objects. A schema without a type gets "type": "object";
        // any other type is rejected.
        private static JsonElement NormalizeObjectSchema(object schema, string toolName, string kind)
        {
            JsonElement element = schema is JsonElement json ? json : VoltaicJsonSerializer.SerializeToElement(schema);
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException($"Tool '{toolName}' {kind} schema must be a JSON object.");
            }

            // The schema must be one the validator can enforce as written: a supported dialect, well-formed keyword
            // values, and references that resolve within it (anything else would otherwise validate permissively).
            string? problem = McpSchemaValidator.CheckSchema(element);
            if (problem != null)
            {
                throw new ArgumentException($"Tool '{toolName}' {kind} schema: {problem}");
            }

            if (element.TryGetProperty("type", out JsonElement type))
            {
                // Input schemas are objects in every revision. An output schema of another type is allowed from
                // 2026-07-28; tools/list omits it for older sessions, whose schema requires an object.
                bool isObject = type.ValueKind == JsonValueKind.String && type.GetString() == "object";
                if (!isObject && kind == "input")
                {
                    throw new ArgumentException($"Tool '{toolName}' {kind} schema must have \"type\": \"object\".");
                }

                return element.Clone();
            }

            // An output schema is kept exactly as written (2026-07-28 allows any output schema); tools/list adapts it for
            // older sessions. An input schema without a type is an object schema.
            if (kind == "output") return element.Clone();

            System.Text.Json.Nodes.JsonObject withType = System.Text.Json.Nodes.JsonObject.Create(element) ?? new System.Text.Json.Nodes.JsonObject();
            System.Text.Json.Nodes.JsonObject copy = new System.Text.Json.Nodes.JsonObject { ["type"] = "object" };
            foreach (KeyValuePair<string, System.Text.Json.Nodes.JsonNode?> property in withType.ToList())
            {
                copy[property.Key] = property.Value?.DeepClone();
            }

            return VoltaicJsonSerializer.SerializeToElement(copy);
        }

        // MRTR: an input response is the result of an input request (ElicitResult, CreateMessageResult, or
        // ListRootsResult). A response recognizable as one of them (by action, by role or model, or by roots) must match
        // its schema (-32602 otherwise); anything else is information the server does not recognize and is ignored.
        private static Dictionary<string, JsonElement>? FilterInputResponses(Dictionary<string, JsonElement>? responses)
        {
            if (responses == null) return null;
            Dictionary<string, JsonElement> recognized = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, JsonElement> entry in responses)
            {
                JsonElement response = entry.Value;
                if (response.ValueKind != JsonValueKind.Object) continue;
                string? problem;
                if (response.TryGetProperty("action", out JsonElement _)) problem = ElicitResultProblem(response);
                else if (response.TryGetProperty("roots", out JsonElement _)) problem = ListRootsResultProblem(response);
                else if (response.TryGetProperty("role", out JsonElement _) || response.TryGetProperty("model", out JsonElement _)) problem = CreateMessageResultProblem(response);
                else continue;

                if (problem != null) throw McpProtocolException.InvalidParams($"Invalid params: inputResponses['{entry.Key}'] {problem}");
                recognized[entry.Key] = response;
            }

            return recognized;
        }

        private static string? ElicitResultProblem(JsonElement response)
        {
            JsonElement action = response.GetProperty("action");
            string? name = action.ValueKind == JsonValueKind.String ? action.GetString() : null;
            if (name != "accept" && name != "decline" && name != "cancel") return "has an action other than accept, decline, or cancel.";
            if (!response.TryGetProperty("content", out JsonElement content)) return null;
            if (content.ValueKind != JsonValueKind.Object) return "has content that is not an object.";
            foreach (JsonProperty field in content.EnumerateObject())
            {
                JsonValueKind kind = field.Value.ValueKind;
                bool valid = kind == JsonValueKind.String || kind == JsonValueKind.Number || kind == JsonValueKind.True || kind == JsonValueKind.False
                    || (kind == JsonValueKind.Array && field.Value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String));
                if (!valid) return $"has a content value '{field.Name}' that is not a string, number, boolean, or string array.";
            }

            return null;
        }

        private static string? ListRootsResultProblem(JsonElement response)
        {
            JsonElement roots = response.GetProperty("roots");
            if (roots.ValueKind != JsonValueKind.Array) return "has roots that are not an array.";
            foreach (JsonElement root in roots.EnumerateArray())
            {
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("uri", out JsonElement uri) || uri.ValueKind != JsonValueKind.String) return "has a root without a string uri.";
                if (root.TryGetProperty("name", out JsonElement rootName) && rootName.ValueKind != JsonValueKind.String) return "has a root whose name is not a string.";
            }

            return null;
        }

        private static string? CreateMessageResultProblem(JsonElement response)
        {
            if (!response.TryGetProperty("role", out JsonElement role) || role.ValueKind != JsonValueKind.String || (role.GetString() != "user" && role.GetString() != "assistant")) return "has a role other than user or assistant.";
            if (!response.TryGetProperty("model", out JsonElement model) || model.ValueKind != JsonValueKind.String) return "has no string model.";
            if (response.TryGetProperty("stopReason", out JsonElement stopReason) && stopReason.ValueKind != JsonValueKind.String) return "has a stopReason that is not a string.";
            if (!response.TryGetProperty("content", out JsonElement content)) return "has no content.";
            if (content.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement block in content.EnumerateArray())
                {
                    if (!IsSamplingContentBlock(block)) return "has a content block of an unknown or malformed type.";
                }

                return null;
            }

            return IsSamplingContentBlock(content) ? null : "has content that is not a content block.";
        }

        // Text, image, audio, tool use, and tool result blocks, with the members their schemas require.
        private static bool IsSamplingContentBlock(JsonElement block)
        {
            if (block.ValueKind != JsonValueKind.Object || !block.TryGetProperty("type", out JsonElement type) || type.ValueKind != JsonValueKind.String) return false;
            switch (type.GetString())
            {
                case "text":
                    return HasString(block, "text");
                case "image":
                case "audio":
                    return HasString(block, "data") && HasString(block, "mimeType");
                case "tool_use":
                    return HasString(block, "id") && HasString(block, "name") && block.TryGetProperty("input", out JsonElement input) && input.ValueKind == JsonValueKind.Object;
                case "tool_result":
                    return HasString(block, "toolUseId") && block.TryGetProperty("content", out JsonElement resultContent) && resultContent.ValueKind == JsonValueKind.Array;
                default:
                    return false;
            }
        }

        private static bool HasString(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String;
        }
    }
}
