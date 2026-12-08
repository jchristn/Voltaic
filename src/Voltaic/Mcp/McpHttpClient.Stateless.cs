namespace Voltaic.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    public partial class McpHttpClient
    {
        /// <summary>
        /// Connects to a server using the stateless Streamable HTTP transport (2026-07-28). No session
        /// is established; each request carries its own <c>_meta</c> and routing headers. This calls
        /// <see cref="DiscoverAsync"/> to verify reachability and, when <paramref name="autoNegotiate"/>
        /// is true, selects a mutually supported protocol version.
        /// </summary>
        /// <param name="baseUrl">The base URL of the server. Must not be null or empty.</param>
        /// <param name="mcpPath">The MCP endpoint path. Default is <c>/mcp</c>.</param>
        /// <param name="protocolVersion">The preferred protocol version. Default is <see cref="McpProtocol.NewestProtocolVersion"/>.</param>
        /// <param name="autoNegotiate">When true, switches to a server-supported version if the preferred one is not offered. Default is true.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>True if discovery succeeded; otherwise false.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="baseUrl"/> is null or empty.</exception>
        public async Task<bool> ConnectStatelessAsync(string baseUrl, string mcpPath = "/mcp", string? protocolVersion = null, bool autoNegotiate = true, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(baseUrl)) throw new ArgumentNullException(nameof(baseUrl));

            using VoltaicOperation? operation = VoltaicOperation.StartConnect(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp);
            try
            {
                Disconnect();

                _BaseUrl = baseUrl.TrimEnd('/');
                _RpcUrl = $"{_BaseUrl}{mcpPath}";
                _EventsUrl = _RpcUrl;
                _Stateless = true;
                _AutoNegotiate = autoNegotiate;
                _ProtocolVersion = String.IsNullOrWhiteSpace(protocolVersion) ? McpProtocol.NewestProtocolVersion : protocolVersion!;

                McpDiscoverResult discover;
                try
                {
                    discover = await DiscoverAsync(token).ConfigureAwait(false);
                }
                catch (McpProtocolException unsupported) when (unsupported.Code == -32022 && autoNegotiate)
                {
                    // The server lists what it supports; pick a stateless-era version both sides implement and retry.
                    string? fallback = PickSupportedStatelessVersion(unsupported.ErrorData);
                    if (fallback == null) throw;
                    LogMessage($"The server does not support {_ProtocolVersion}; retrying with {fallback}");
                    _ProtocolVersion = fallback;
                    discover = await DiscoverAsync(token).ConfigureAwait(false);
                }

                if (autoNegotiate && discover.SupportedVersions != null && discover.SupportedVersions.Count > 0
                    && !discover.SupportedVersions.Contains(_ProtocolVersion))
                {
                    foreach (string candidate in discover.SupportedVersions)
                    {
                        if (McpProtocol.IsSupportedVersion(candidate) && McpProtocol.GetEra(candidate) == McpProtocolEra.Stateless)
                        {
                            _ProtocolVersion = candidate;
                            break;
                        }
                    }
                }

                _ConnectedUtc = DateTime.UtcNow;
                LogMessage($"Connected to {baseUrl} via stateless Streamable HTTP ({_ProtocolVersion})");
                RaiseConnected();
                return true;
            }
            catch (Exception ex)
            {
                operation?.Fail(ex);
                LogMessage($"Stateless connection failed: {ex.Message}");
                _Stateless = false;
                return false;
            }
        }

        /// <summary>
        /// Calls the <c>server/discover</c> RPC and returns the parsed discovery result (2026-07-28).
        /// </summary>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The discovery result.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the client has not been initialized.</exception>
        /// <exception cref="McpProtocolException">Thrown when the server returns a JSON-RPC error.</exception>
        public async Task<McpDiscoverResult> DiscoverAsync(CancellationToken token = default)
        {
            JsonRpcResponse response = await SendStatelessAsync("server/discover", null, null, token).ConfigureAwait(false);
            if (response.Error != null)
            {
                throw new McpProtocolException(response.Error.Code, response.Error.Message ?? "server/discover failed.", response.Error.Data);
            }

            McpDiscoverResult? discover = DeserializeResult<McpDiscoverResult>(response.Result);
            if (discover != null)
            {
                return discover;
            }

            throw new McpProtocolException(-32603, "Invalid server/discover response.");
        }

        /// <summary>
        /// Sends a single stateless (2026-07-28) JSON-RPC request. The client injects the required
        /// <c>_meta</c> (protocol version, client info, client capabilities) into the params and sets
        /// the <c>MCP-Protocol-Version</c>, <c>Mcp-Method</c>, and <c>Mcp-Name</c> routing headers. <c>Mcp-Name</c>
        /// is <paramref name="name"/> when supplied, otherwise <c>params.name</c> or <c>params.uri</c> for
        /// <c>tools/call</c>, <c>prompts/get</c>, and <c>resources/read</c>; values that are not plain header-safe
        /// ASCII are sent in the <c>=?base64?...?=</c> form.
        /// <para>
        /// Tool parameters that a tool definition annotates with <c>x-mcp-header</c> are mirrored into
        /// <c>Mcp-Param-{Name}</c> headers on <c>tools/call</c>, using the definitions from the most recent
        /// <c>tools/list</c>. Tool definitions whose annotations are invalid are removed from <c>tools/list</c> results,
        /// and a warning naming the tool and the reason is written to <see cref="Log"/>. When a <c>tools/call</c> is
        /// rejected with <c>HeaderMismatch</c> (<c>-32020</c>), the client lists the tools again and retries once.
        /// </para>
        /// The raw response is returned, including error responses.
        /// </summary>
        /// <param name="method">The JSON-RPC method. Must not be null or empty.</param>
        /// <param name="parameters">The request parameters as a field map, or null.</param>
        /// <param name="name">The routing name for the <c>Mcp-Name</c> header (the tool name or resource URI), or null to take it from the parameters.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The JSON-RPC response.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="method"/> is null or empty.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the client has not been initialized.</exception>
        public Task<JsonRpcResponse> SendStatelessAsync(string method, IReadOnlyDictionary<string, object?>? parameters, string? name, CancellationToken token = default)
        {
            return SendStatelessAsync(method, parameters, name, 0, token);
        }

        private async Task<JsonRpcResponse> SendStatelessAsync(string method, IReadOnlyDictionary<string, object?>? parameters, string? name, int timeoutMs, CancellationToken token)
        {
            using VoltaicOperation? operation = VoltaicOperation.StartClientCall(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, method);
            _ProgressTracker.Track(parameters);
            try
            {
                JsonRpcResponse response = await SendStatelessTrackedAsync(method, parameters, name, timeoutMs, token).ConfigureAwait(false);
                RecordResponse(operation, response);
                RaiseHeldProgress(parameters);
                return response;
            }
            catch (Exception ex)
            {
                operation?.FailCall(ex, token);
                throw;
            }
            finally
            {
                _ProgressTracker.Untrack(parameters);
            }
        }

        private async Task<JsonRpcResponse> SendStatelessTrackedAsync(string method, IReadOnlyDictionary<string, object?>? parameters, string? name, int timeoutMs, CancellationToken token)
        {
            if (String.IsNullOrEmpty(method)) throw new ArgumentNullException(nameof(method));

            JsonRpcResponse response = await SendStatelessCoreAsync(method, parameters, name, timeoutMs, token).ConfigureAwait(false);
            if (response.Error != null && response.Error.Code == -32022 && _AutoNegotiate)
            {
                // The server no longer supports the version in use: switch to one it lists and send the request again.
                string? fallback = PickSupportedStatelessVersion(response.Error.Data);
                if (fallback != null && !StringComparer.Ordinal.Equals(fallback, _ProtocolVersion))
                {
                    LogMessage($"The server does not support {_ProtocolVersion}; retrying {method} with {fallback}");
                    _ProtocolVersion = fallback;
                    response = await SendStatelessCoreAsync(method, parameters, name, timeoutMs, token).ConfigureAwait(false);
                }
            }

            if (StringComparer.Ordinal.Equals(method, "tools/call") && response.Error != null && response.Error.Code == -32020)
            {
                LogMessage($"tools/call was rejected with HeaderMismatch ({response.Error.Message}); refreshing tool definitions and retrying once");
                await RefreshToolDefinitionsAsync(token).ConfigureAwait(false);
                response = await SendStatelessCoreAsync(method, parameters, name, timeoutMs, token).ConfigureAwait(false);
            }

            return response;
        }

        private async Task<JsonRpcResponse> SendStatelessCoreAsync(string method, IReadOnlyDictionary<string, object?>? parameters, string? name, int timeoutMs, CancellationToken token, bool reissued = false)
        {
            if (_HttpClient == null || String.IsNullOrEmpty(_RpcUrl))
                throw new InvalidOperationException("Client not initialized. Call ConnectStatelessAsync first.");

            Dictionary<string, object?> paramsObject = BuildStatelessParams(parameters);
            JsonRpcRequest request = new JsonRpcRequest
            {
                Method = method,
                Params = paramsObject,
                Id = Guid.NewGuid().ToString()
            };

            DateTime sentUtc = DateTime.UtcNow;
            string requestJson = VoltaicJsonSerializer.Serialize(request);
            LogMessage($"Sending stateless request: {requestJson}");
            RaiseRequestSent(new RequestSentEventArgs(request));

            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                // Timeout.Infinite keeps a long-lived request (a subscription stream) open until it is cancelled.
                cts.CancelAfter(timeoutMs == Timeout.Infinite ? Timeout.Infinite : (timeoutMs > 0 ? timeoutMs : _RequestTimeoutMs));

                using HttpRequestMessage httpRequest = new HttpRequestMessage(HttpMethod.Post, _RpcUrl);
                VoltaicTraceContext.Inject(httpRequest);
                httpRequest.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");
                httpRequest.Headers.Accept.ParseAdd("application/json");
                httpRequest.Headers.Accept.ParseAdd("text/event-stream");
                httpRequest.Headers.Add(McpProtocol.ProtocolVersionHeader, _ProtocolVersion);
                httpRequest.Headers.Add(McpProtocol.MethodHeader, method);
                string? routingName = name ?? GetRoutingName(method, parameters);
                if (!String.IsNullOrEmpty(routingName))
                {
                    httpRequest.Headers.TryAddWithoutValidation(McpProtocol.NameHeader, McpHeaderParameters.Encode(routingName!));
                }

                if (StringComparer.Ordinal.Equals(method, "tools/call") && !String.IsNullOrEmpty(routingName))
                {
                    AddParamHeaders(httpRequest, routingName!, parameters);
                }

                HttpResponseMessage httpResponse = await _HttpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                string responseJson;
                try
                {
                    responseJson = await ReadResponseBodyAsync(httpResponse, request.Id, cts.Token).ConfigureAwait(false);
                }
                catch (Exception broken) when (!reissued && !cts.IsCancellationRequested && (broken is IOException || broken is HttpRequestException))
                {
                    // The connection broke before the response arrived; 2026-07-28 clients must re-issue with a new ID.
                    LogMessage($"The response for {method} broke off ({broken.Message}); re-issuing the request");
                    return await SendStatelessCoreAsync(method, parameters, name, timeoutMs, token, true).ConfigureAwait(false);
                }

                LogMessage($"Received stateless response ({(int)httpResponse.StatusCode}): {responseJson}");

                if (String.IsNullOrEmpty(responseJson))
                {
                    // A broken response stream loses the request; 2026-07-28 clients must re-issue it with a new ID.
                    if (!reissued && StringComparer.OrdinalIgnoreCase.Equals(httpResponse.Content.Headers.ContentType?.MediaType, "text/event-stream"))
                    {
                        LogMessage($"The response stream for {method} ended without a response; re-issuing the request");
                        return await SendStatelessCoreAsync(method, parameters, name, timeoutMs, token, true).ConfigureAwait(false);
                    }

                    throw new McpProtocolException(-32603, $"Empty stateless response (HTTP {(int)httpResponse.StatusCode}).");
                }

                JsonRpcResponse? response = VoltaicJsonSerializer.Deserialize<JsonRpcResponse>(responseJson, JsonLimits.Serializer);
                if (response == null)
                {
                    throw new McpProtocolException(-32603, "Invalid stateless response from server.");
                }

                // resultType values this client does not recognize make the result invalid (a missing one is "complete",
                // for servers that predate the field).
                string? resultType = ReadResultType(response.Result);
                if (response.Error == null && resultType != null && resultType != McpResult.ResultTypeComplete && resultType != McpResult.ResultTypeInputRequired)
                {
                    LogMessage($"Rejecting a {method} result with unrecognized resultType '{resultType}'");
                    response = new JsonRpcResponse
                    {
                        Id = response.Id,
                        Error = new JsonRpcError { Code = -32603, Message = $"The server returned an unrecognized resultType '{resultType}'." }
                    };
                }

                if (StringComparer.Ordinal.Equals(method, "tools/list") && response.Error == null)
                {
                    response.Result = FilterToolDefinitions(response.Result);
                }

                RaiseResponseReceived(new ResponseReceivedEventArgs(request, response, sentUtc));
                return response;
            }
        }

        /// <summary>
        /// Sends a stateless request and deserializes the successful result into <typeparamref name="T"/>.
        /// </summary>
        /// <typeparam name="T">The result type.</typeparam>
        /// <param name="method">The JSON-RPC method.</param>
        /// <param name="parameters">The request parameters as a field map, or null.</param>
        /// <param name="name">The routing name for the <c>Mcp-Name</c> header, or null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The deserialized result.</returns>
        /// <exception cref="McpProtocolException">Thrown when the server returns a JSON-RPC error.</exception>
        public async Task<T> CallStatelessAsync<T>(string method, IReadOnlyDictionary<string, object?>? parameters = null, string? name = null, CancellationToken token = default)
        {
            JsonRpcResponse response = await SendStatelessAsync(method, parameters, name, token).ConfigureAwait(false);
            if (response.Error != null)
            {
                throw new McpProtocolException(response.Error.Code, response.Error.Message ?? "Stateless request failed.", response.Error.Data);
            }

            return DeserializeResult<T>(response.Result)!;
        }

        // Answers every input request with the registered request handler for its method; null when one cannot be
        // answered (no handler, an error, or a cancellation).
        private async Task<IReadOnlyDictionary<string, object?>?> AnswerInputRequestsAsync(McpInputRequiredResult inputRequired, CancellationToken token)
        {
            if (inputRequired.InputRequests == null || inputRequired.InputRequests.Count == 0) return null;
            Dictionary<string, object?> responses = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, McpInputRequest> entry in inputRequired.InputRequests)
            {
                if (!_RequestDispatcher.HasHandler(entry.Value.Method))
                {
                    LogMessage($"No request handler is registered for input request '{entry.Key}' ({entry.Value.Method})");
                    return null;
                }

                JsonRpcRequest request = new JsonRpcRequest { Method = entry.Value.Method, Params = entry.Value.Params, Id = "input-" + entry.Key };
                JsonRpcResponse? answer = await _RequestDispatcher.DispatchAsync(request, token).ConfigureAwait(false);
                if (answer == null || answer.Error != null)
                {
                    LogMessage($"The handler for input request '{entry.Key}' ({entry.Value.Method}) did not produce a result");
                    return null;
                }

                responses[entry.Key] = answer.Result;
            }

            return responses;
        }

        /// <summary>
        /// Calls a tool over the stateless transport, following the Multi Round-Trip Requests (MRTR)
        /// pattern. When the server responds with an input-required result and
        /// <paramref name="provideInputResponses"/> is supplied, the client gathers the responses and
        /// retries the original call — echoing the server's <c>requestState</c> — until a final result
        /// arrives or <paramref name="maxInputRounds"/> is exhausted. A server may request only the kinds of input the
        /// client declares, so add the matching entries (for example <c>elicitation</c>) to
        /// <see cref="ClientCapabilities"/> before calling; otherwise the server answers <c>-32021</c>.
        /// </summary>
        /// <param name="name">The tool name. Must not be null or empty.</param>
        /// <param name="arguments">The tool arguments, or null.</param>
        /// <param name="provideInputResponses">Callback that returns the responses for an input-required result, or null to answer each input request with the handler registered for its method through <see cref="RegisterRequestHandler"/>. When a request has no handler or its handler fails, the input-required result is returned without retrying.</param>
        /// <param name="maxInputRounds">The maximum number of input rounds to satisfy. Default is 3. Minimum meaningful value is 1.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The final (or last) JSON-RPC response.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="name"/> is null or empty.</exception>
        public async Task<JsonRpcResponse> CallToolStatelessAsync(
            string name,
            object? arguments = null,
            Func<McpInputRequiredResult, IReadOnlyDictionary<string, object?>>? provideInputResponses = null,
            int maxInputRounds = 3,
            CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));

            IReadOnlyDictionary<string, object?>? pendingResponses = null;
            string? requestState = null;
            int round = 0;

            while (true)
            {
                Dictionary<string, object?> toolParams = new Dictionary<string, object?>(StringComparer.Ordinal) { { "name", name } };
                if (arguments != null)
                {
                    toolParams["arguments"] = arguments;
                }

                if (pendingResponses != null)
                {
                    toolParams["inputResponses"] = pendingResponses;
                }

                if (requestState != null)
                {
                    toolParams["requestState"] = requestState;
                }

                JsonRpcResponse response = await SendStatelessAsync("tools/call", toolParams, name, token).ConfigureAwait(false);
                if (response.Error != null)
                {
                    return response;
                }

                McpInputRequiredResult? inputRequired = TryParseInputRequired(response.Result);
                if (inputRequired == null)
                {
                    return response;
                }

                round++;
                if (round > maxInputRounds)
                {
                    return response;
                }

                // Without a callback, the handlers registered with RegisterRequestHandler answer the input requests
                // (the client declared the matching capabilities for them).
                pendingResponses = provideInputResponses != null
                    ? provideInputResponses(inputRequired)
                    : await AnswerInputRequestsAsync(inputRequired, token).ConfigureAwait(false);
                if (pendingResponses == null)
                {
                    return response;
                }

                requestState = inputRequired.RequestState;
            }
        }

        private Dictionary<string, object?> BuildStatelessParams(IReadOnlyDictionary<string, object?>? parameters)
        {
            Dictionary<string, object?> result = new Dictionary<string, object?>(StringComparer.Ordinal);
            Dictionary<string, object?> callerMeta = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (parameters != null)
            {
                foreach (KeyValuePair<string, object?> entry in parameters)
                {
                    if (entry.Key == "_meta" && entry.Value != null)
                    {
                        JsonElement metaElement = entry.Value is JsonElement json ? json : VoltaicJsonSerializer.SerializeToElement(entry.Value);
                        if (metaElement.ValueKind == JsonValueKind.Object)
                        {
                            foreach (JsonProperty property in metaElement.EnumerateObject()) callerMeta[property.Name] = property.Value.Clone();
                        }

                        continue;
                    }

                    result[entry.Key] = entry.Value;
                }
            }

            Dictionary<string, object?> clientInfo = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                { "name", _ClientName },
                { "version", _ClientVersion }
            };

            Dictionary<string, object?> meta = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                { McpProtocol.MetaProtocolVersionKey, _ProtocolVersion },
                { McpProtocol.MetaClientInfoKey, clientInfo },
                { McpProtocol.MetaClientCapabilitiesKey, BuildClientCapabilities() }
            };

            foreach (KeyValuePair<string, object?> entry in callerMeta)
            {
                if (!meta.ContainsKey(entry.Key)) meta[entry.Key] = entry.Value;
            }

            result["_meta"] = meta;
            return result;
        }

        // The Mcp-Name source for tools/call and prompts/get is params.name; for resources/read it is params.uri.
        private static string? GetRoutingName(string method, IReadOnlyDictionary<string, object?>? parameters)
        {
            if (parameters == null) return null;
            string key = StringComparer.Ordinal.Equals(method, "resources/read") ? "uri" : "name";
            if (!StringComparer.Ordinal.Equals(method, "tools/call") && !StringComparer.Ordinal.Equals(method, "prompts/get") && !StringComparer.Ordinal.Equals(method, "resources/read")) return null;
            if (!parameters.TryGetValue(key, out object? value) || value == null) return null;
            if (value is string text) return text;
            JsonElement element = value is JsonElement json ? json : VoltaicJsonSerializer.SerializeToElement(value);
            return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
        }

        // Mirrors the arguments of x-mcp-header parameters into Mcp-Param-{Name} headers (2026-07-28). A parameter
        // without a value in the arguments gets no header.
        private void AddParamHeaders(HttpRequestMessage httpRequest, string toolName, IReadOnlyDictionary<string, object?>? parameters)
        {
            if (!_ToolHeaderParameters.TryGetValue(toolName, out List<McpHeaderParameter>? headerParameters) || headerParameters.Count == 0) return;
            if (parameters == null || !parameters.TryGetValue("arguments", out object? argumentObject) || argumentObject == null) return;

            JsonElement arguments = argumentObject is JsonElement element ? element : VoltaicJsonSerializer.SerializeToElement(argumentObject);
            foreach (McpHeaderParameter parameter in headerParameters)
            {
                if (!McpHeaderParameters.TryGetValue(arguments, parameter.Path, out JsonElement value)) continue;
                string? headerValue = McpHeaderParameters.FormatValue(value, parameter.Type);
                if (headerValue != null) httpRequest.Headers.TryAddWithoutValidation(parameter.HeaderName, headerValue);
            }
        }

        // Removes tool definitions with invalid x-mcp-header annotations from a tools/list result, as clients must, and
        // records the header parameters of the valid ones for later tools/call requests.
        private object? FilterToolDefinitions(object? result)
        {
            if (result == null) return null;

            JsonElement root = result is JsonElement element ? element : VoltaicJsonSerializer.SerializeToElement(result);
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tools", out JsonElement tools) || tools.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            List<JsonElement> kept = new List<JsonElement>();
            bool removedAny = false;
            foreach (JsonElement tool in tools.EnumerateArray())
            {
                string? toolName = tool.ValueKind == JsonValueKind.Object && tool.TryGetProperty("name", out JsonElement nameElement) && nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString()
                    : null;
                JsonElement inputSchema = tool.ValueKind == JsonValueKind.Object && tool.TryGetProperty("inputSchema", out JsonElement schemaElement) ? schemaElement : default;

                List<McpHeaderParameter>? headerParameters = McpHeaderParameters.TryExtract(inputSchema, out string? error);
                if (headerParameters == null)
                {
                    LogMessage($"Warning: tool '{toolName}' was removed from tools/list because its x-mcp-header annotations are invalid: {error}");
                    if (toolName != null) _ToolHeaderParameters.TryRemove(toolName, out List<McpHeaderParameter>? _);
                    removedAny = true;
                    continue;
                }

                if (toolName != null) _ToolHeaderParameters[toolName] = headerParameters;
                kept.Add(tool);
            }

            if (!removedAny) return result;

            Dictionary<string, JsonElement> rebuilt = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                rebuilt[property.Name] = property.NameEquals("tools") ? VoltaicJsonSerializer.SerializeToElement(kept) : property.Value;
            }

            return VoltaicJsonSerializer.SerializeToElement(rebuilt);
        }

        // Lists every page of tools so the x-mcp-header definitions are current.
        private async Task RefreshToolDefinitionsAsync(CancellationToken token)
        {
            string? cursor = null;
            for (int page = 0; page < 100; page++)
            {
                Dictionary<string, object?>? parameters = cursor == null ? null : new Dictionary<string, object?>(StringComparer.Ordinal) { { "cursor", cursor } };
                JsonRpcResponse listed = await SendStatelessCoreAsync("tools/list", parameters, null, 0, token).ConfigureAwait(false);
                if (listed.Error != null || listed.Result == null) return;

                JsonElement result = listed.Result is JsonElement element ? element : VoltaicJsonSerializer.SerializeToElement(listed.Result);
                cursor = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("nextCursor", out JsonElement next) && next.ValueKind == JsonValueKind.String
                    ? next.GetString()
                    : null;
                if (String.IsNullOrEmpty(cursor)) return;
            }
        }

        private static string? PickSupportedStatelessVersion(object? errorData)
        {
            if (errorData == null) return null;
            JsonElement data = errorData is JsonElement json ? json : VoltaicJsonSerializer.SerializeToElement(errorData);
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("supported", out JsonElement supported) || supported.ValueKind != JsonValueKind.Array) return null;

            foreach (JsonElement candidate in supported.EnumerateArray())
            {
                string? version = candidate.ValueKind == JsonValueKind.String ? candidate.GetString() : null;
                if (version != null && McpProtocol.IsSupportedVersion(version) && McpProtocol.GetEra(version) == McpProtocolEra.Stateless) return version;
            }

            return null;
        }

        private static string? ReadResultType(object? result)
        {
            if (result == null) return null;
            JsonElement element = result is JsonElement json ? json : VoltaicJsonSerializer.SerializeToElement(result);
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("resultType", out JsonElement value)) return null;

            // A resultType that is not a string is unrecognized too; its raw JSON is returned so it is rejected.
            return value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
        }

        private static T? DeserializeResult<T>(object? result)
        {
            if (result == null)
            {
                return default;
            }

            string raw = VoltaicJsonSerializer.Serialize(result);
            return VoltaicJsonSerializer.Deserialize<T>(raw, JsonLimits.Serializer);
        }

        private static McpInputRequiredResult? TryParseInputRequired(object? result)
        {
            if (result == null)
            {
                return null;
            }

            string raw = VoltaicJsonSerializer.Serialize(result);
            ResultTypeProbe? probe = VoltaicJsonSerializer.Deserialize<ResultTypeProbe>(raw, JsonLimits.Serializer);
            if (probe != null && StringComparer.Ordinal.Equals(probe.ResultType, "input_required"))
            {
                return VoltaicJsonSerializer.Deserialize<McpInputRequiredResult>(raw, JsonLimits.Serializer);
            }

            return null;
        }

        internal sealed class ResultTypeProbe
        {
            [JsonPropertyName("resultType")]
            public string? ResultType { get; set; }
        }
    }
}
