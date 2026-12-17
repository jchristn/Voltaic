# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

Voltaic is a JSON-RPC 2.0, Model Context Protocol (MCP), and Agent2Agent (A2A) implementation for .NET 8.0 and .NET 10.0. The library provides TCP JSON-RPC, MCP stdio/Streamable HTTP/TCP/WebSocket transports, and dependency-light A2A JSON-RPC/HTTP+JSON/gRPC/SSE hosting. Voltaic v2.7.0 recognizes five MCP protocol revisions (`2024-11-05`, `2025-03-26`, `2025-06-18`, `2025-11-25`, and the stateless `2026-07-28`) via the `McpProtocol` version registry and `McpVersionResolver`. `McpProtocol.LatestProtocolVersion` remains `2025-11-25` as the default handshake version; `McpProtocol.NewestProtocolVersion` is `2026-07-28`. `initialize` negotiates at most `McpProtocol.NewestHandshakeProtocolVersion` (`2025-11-25`, configurable per server with `MaximumHandshakeProtocolVersion`); `2026-07-28` is reached without a handshake: on `McpHttpServer` through the stateless HTTP path, and on stdio/TCP/WebSocket when a request's `_meta` protocol version names it (`McpMessageProcessor` resolves the version per request through `McpStatelessDispatcher`; `server/discover` is registered on every server). Stateless results carry `resultType` and cacheable results carry `ttlMs`/`cacheScope` (see `McpStatelessResultStamper`). Authenticated and unauthenticated `McpHttpServer` requests share one pipeline. A2A protocol version is `1.0`. The multi-version work is tracked in `archive/UPDATED_MCP_VERSION.md`.

Since v2.0.0, every MCP server always registers the MCP protocol methods (`RegisterProtocolMethods()`), including a protocol `ping` that returns `McpEmptyResult` (`{}`). The diagnostic tools `echo` and `getTime` are opt-in through the `includeDiagnosticTools` constructor parameter (default `false`; `RegisterDiagnosticTools()`), and `getSessions`/`getClients` no longer exist. `RegisterTool` registers a tool only in the `McpEndpoint` registry, so tools are reachable only through `tools/call` (never as bare JSON-RPC methods); `UnregisterTool` removes one. `McpSchemaValidator` enforces `additionalProperties` and `patternProperties`. `JsonRpcServer` registers its diagnostic methods (`ping`, `echo`, `getTime`, `add`) only with `includeDiagnosticMethods: true`. See `MIGRATE_V1_TO_V2.md` and `archive/DEFAULT_TOOL_FIX.md`.

Since v2.1.0 (security release), the HttpListener-based servers (`McpHttpServer`, `McpWebsocketsServer`, `A2AHttpServer`) share request gates in the internal `HttpAccessGuard`: loopback-only clients when bound to a loopback name (`RestrictToLoopbackClients`, via `LoopbackAddresses`), browser `Origin` validation (`OriginPolicy`; 403 before preflight and auth), CORS that echoes the allowed origin (never `*`), and auth-failure responses that write `AuthenticationResult.Headers` (`BearerChallenge` builds `WWW-Authenticate`). `McpHttpServer` creates handshake sessions only on a successful `initialize`: sessionless `POST /mcp` gets 400 (except `initialize`/`ping`), unknown/expired/terminated session IDs get 404 (`McpProtocolException.SessionNotFound()`, `-32001`) and are never adopted, sessionless `POST /rpc` runs on an unregistered connection, sessions are bound to the creating principal (`ClientConnection.Caller`), and `RequireInitializedSessions = false` restores issuance for ping-first clients. `POST /mcp` requires `application/json`. `McpWebsocketsServer` has an `AuthenticationHandler` on the upgrade request and pushes `ClientConnection.Caller` as `RpcCallContext` per message; `McpWebsocketsClient.SetRequestHeader` sends upgrade headers. `MessageFraming` accepts only `Content-Length`/`Content-Type` header lines. `McpHttpClient.ConnectAsync`/`ConnectStreamableAsync` perform `initialize` + `notifications/initialized`. Since v2.1.1: client-sent JSON-RPC responses get 202, header-less handshake requests assume `McpProtocol.HeaderlessProtocolVersion` (`2025-03-26`), stateless requests must carry the `_meta` protocol version (else 400 `-32020`), and `McpHttpServer.ProtectedResourceMetadata` is served unauthenticated at `/.well-known/oauth-protected-resource`. Deliberate spec differences are listed in the README "Specification conformance" section. Since v2.1.2: invalid tool arguments return an `isError` tool result (not `-32602`); `initialize` with an unknown version negotiates the cap; `A2AHttpServer` delivers push notifications (`PushNotificationUrlValidator` guards webhook URLs against SSRF, using `A2AWebhookAddressPolicy`); A2A JSON-RPC errors use HTTP 200; `A2AGrpcServer` has `OriginPolicy`/`RestrictToLoopbackClients` and authenticates the extended card. Every public member must have XML docs: `CS1591` is a build error in `Voltaic.csproj`. Test fixtures call `StartAsync` directly (not via `Task.Run`) so readiness probes never hit a closed port; a refused loopback connect costs about 2 s on Windows. Since v2.1.3: stdio/TCP/WebSocket serve `2026-07-28` per request (`McpStatelessDispatcher`); tool handlers see the Multi Round-Trip state through the ambient `McpToolCallContext` (`InputResponses`, `RequestState`, `IsRetry`, `CanRequestInput`), and an `McpInputRequiredResult` returned to a handshake-era caller becomes an `isError` result; `McpHttpClient` reads SSE responses to POST requests; A2A push configs are the flat v1.0 shape (`TaskPushNotificationConfigJsonConverter`, `CreateTaskPushNotificationConfigRequestJsonConverter`; legacy nested shapes and `configId` are still read); `A2AProtocol.ListTaskPushNotificationConfig` is `ListTaskPushNotificationConfigs` (the singular name is still accepted); HTTP+JSON errors are `google.rpc.Status` with an `ErrorInfo` reason (`A2ARestErrors`); `A2AGrpcServer` exposes the push settings, listens on `127.0.0.1` and `::1` for `localhost` (and `0.0.0.0` and `::` for `*`/`+`), and stops Watson through `Stop()` rather than a cancelled start token (which left the socket bound). Since v2.1.4: every client answers server requests through the internal `Core/ClientRequestDispatcher` (`ping` -> `{}` on MCP clients, `RegisterRequestHandler`, else `-32601`; `McpTcpClient` calls `AnswerPingRequests()`), with a send lock per client; `McpEndpoint.CallToolAsync` turns handler exceptions into `isError` results (except `McpProtocolException` and cancellation) with a generic text unless the exception is `McpToolException` or `IncludeToolExceptionMessages` is set (details go to `Log` via `McpEndpoint.ErrorLog`), and output-schema violations are `-32603`; `McpHttpServer` has no `ping` auth bypass, rejects sessionless handshake-era `ping` on `/mcp`, treats `RequireInitializedSessions` as an obsolete no-op, and makes `GET /mcp` resumable (`SseStreamLog`, `SseSessionStreams`, priming event, `Last-Event-ID` replay, `Claim` cancels the abandoned writer); `x-mcp-header` rules live in `McpHeaderParameters` (validated at `RegisterTool`, enforced by `ValidateParamHeaders` on stateless `tools/call`, mirrored and filtered by `McpHttpClient`); `McpHttpClient` parses SSE with `Core/SseEventReader` and reconnects/resumes streams. Since v2.1.5 (full MUST/SHOULD conformance): stdio, TCP, and WebSocket servers and the HTTP server share the internal `McpMessageProcessor` (envelope validation via `McpEnvelope`, initialize-first and initialize-once, batches only on `2025-03-26`, concurrent dispatch, `notifications/cancelled`, stateless `_meta` checks, `McpVersionCompatibility` downgrades) with per-connection `McpSessionState` in `ClientConnection.ProtocolState` (negotiated version, capabilities, log level, subscriptions, in-flight `McpInFlightRequest`s); `McpRequestScope` is the ambient per-request state behind `McpToolCallContext.ReportProgressAsync`/`LogAsync`; `McpServerNotifications` fans out list_changed (initialized sessions), resources/updated (subscribers), log (level-filtered), and progress (in-flight token owner, increasing). `JsonRpcServer` has `private protected` `ProcessMessageAsync`/`OnClientConnected`/`OnClientDisconnected`/`WriteToClientAsync` hooks and `McpTcpServer` accepts newline-delimited JSON (`AcceptNewlineFraming`). `McpHttpServer` writes POST responses through `McpHttpResponseWriter` (JSON, or SSE once a notification is sent), cancels stateless requests when a keep-alive write fails (`ResponseKeepAliveMs`), always sends a `WWW-Authenticate` challenge on 401, maps `McpInsufficientScopeException`/`AuthenticationResult.InsufficientScope` to 403 `insufficient_scope`, and checks the session owner on DELETE. Stream clients auto-initialize (`McpClientHandshake`, `AutoInitialize`), send `notifications/cancelled`, and accept batches; `McpTcpClient.NewlineDelimited` defaults to true. The servers' `ProtocolVersion` property is obsolete. Since v2.1.6: WebSocket reads are decoded with a stateful `Decoder`; `McpSessionState` remembers early cancels and `McpInFlightRequest.IsActive` stops progress/log after cancel or completion; `ClientRequestDispatcher` tracks server requests so `notifications/cancelled` suppresses the client response; `McpClientCapabilityPath` checks dotted capabilities for input requests; `McpHttpResponseWriter` logs session POST streams in `SseSessionStreams.OpenRequestStream` (event IDs, priming from 2025-11-25) so `GET` with `Last-Event-ID` resumes them; `HttpAccessGuard.WithResourceMetadata` adds `resource_metadata` to Bearer challenges. Since v2.1.7: `McpSchemaDocument` (dialects, `$anchor`/`$id`/`$dynamicRef` resolution) and `McpSchemaEvaluated` (unevaluated* annotations) back `McpSchemaValidator`; `McpSchemaValidator.CheckSchema` runs at `RegisterTool`; `McpSessionState` ignores late cancels for finished IDs, claims `initialize` atomically, owns the server `McpPinger` and a `Closed` token that ends GET streams; clients run `McpPinger` after `initialize`; `McpEndpoint.ListChanged` drives automatic `list_changed`; `McpHttpResponseWriter` cancels stateless requests on a failed write (`ResponseKeepAliveMs` defaults to 0); `McpHttpClient.RecoverSessionAsync` handles every 404; `McpProcessSignals` sends SIGTERM on stdio shutdown; `ClientConnection.Dispose` releases (does not dispose) its queue semaphore. Since v2.1.8: schemas are dialect-exact (`McpSchemaDocument.IsDraft07` gates keywords; `McpSchemaResource` scopes pointers/anchors per `$id`; `Enter`/`Exit` maintain the dynamic scope for `$dynamicRef`); `pattern` compiles with `RegexOptions.ECMAScript` first; `McpHttpServer.ExtractStatelessSignals` picks the `Mcp-Name` source by method; `McpClient` sets UTF-8 stdio encodings; `McpMessageProcessor.HandleAsync` records every answered or rejected request ID (`McpSessionState.RecordFinished`); `McpPinger` treats `PingFailureThreshold` consecutive failures as a connection failure (`McpSessionState.Terminate`); rejected notifications get 400 and batch insufficient scope 403 on HTTP; `McpHttpClient` stateless `CallAsync`/`NotifyAsync` go through the stateless path. Since v2.1.9: `McpSchemaKeywords` defines which keywords hold subschemas per dialect (`McpSchemaDocument.Index` walks only those; a draft-07 `$ref` hides its siblings) and the structural rules `McpSchemaValidator.CheckSchema` enforces at registration (`FindMalformed`); `McpSchemaPattern.Translate` rewrites ECMA-262 `$`, `.`, `\d`, `\w`, `\s` (also inside classes, `[]`, `[^]`) before compiling; `McpVersionCompatibility` turns boolean property subschemas into objects before 2026-07-28 and `McpEndpoint` requires object output under a typeless object-only schema on handshake sessions; `McpSessionState.NotificationsReady` (set after the `initialize` response is written, or at HTTP session registration) gates `McpServerNotifications`; `RecordFinished` also drops early cancels and runs for malformed requests and refused batch elements; a timed-out server ping sends `notifications/cancelled`; `ClientRequestDispatcher` tracks finished IDs, answers null IDs with `-32600` and non-object results with `-32603` (MCP clients), and refuses batches through `AcceptsBatches`/`RefuseBatch` (`McpClientHandshake.AllowsBatches`); `McpHttpServer` serves protected resource metadata only at the resource-derived path, ends `/events` with its session, refuses 2026-07-28 elements in HTTP batches, parses stateless signals with `JsonDocument`, and has `MaxResumableStreamsPerSession`; `McpHttpClient` routes `CallAsync<T>` statelessly, honors per-call timeouts, re-issues on a broken body, and resets stateless mode in `Disconnect`; the stdio server writes `\n` line endings. Since v2.1.10: `McpMessageProcessor.IsRequestWithoutId` drops (HTTP: 400) any non-`notifications/*` method sent without an `id`; `McpSessionState.ReserveRequest` and `ClientRequestDispatcher.Reserve` reserve request IDs in message order before the thread-pool dispatch, and cancel/begin run under one lock, so a following cancellation always applies (also to reused 2026-07-28 IDs); `McpStatelessResultStamper.Stamp` adds `resultType` and the caching hints to the serialized JSON by method (`McpStatelessResultStamp` is gone); `McpServer.RunAsync` races each stdin read against the run token; progress is rate-limited by `ProgressIntervalMs` on servers (`McpInFlightRequest.ShouldSendProgress`) and filtered on clients by the internal `Core/ProgressTracker` (active tokens, same bound); stream clients have `InitializeTimeoutMs`/`InitializeAsync(int, ...)`; `ResponseKeepAliveMs` defaults to 15000; `McpSchemaPattern` also translates `\u{...}` and ECMA-262 property names, keeps Annex B hyphens literal, escapes a re-wrapped leading `^`, and throws (so registration rejects) on .NET-only escapes, non-ECMA groups, and script properties; draft-07 `$ref` objects still index and check their sibling containers; `McpHeaderParameters.Extract(schema, strictIntegerBounds)` is strict for `RegisterTool` and spec-only for the client; `McpHttpServer.IsRejectedNotification` classifies by message shape, the health check yields to an endpoint at `/`, and `ProtectedResourceMetadata.Resource` must be an http(s) URL; `McpHttpClient` resumes POST streams without a session and answers stateless input requests with registered handlers. Since v2.1.11: `pattern` runs on Voltaic's own ECMA-262 engine (`McpEcmaRegex` = `McpRegexParser` (u-flag syntax plus three Annex B forms) -> `McpRegexNode` -> `McpRegexCompiler` -> `McpRegexProgram`/`McpRegexInstruction`, run by `McpRegexMatcher`, an explicit-stack backtracking VM over code points with a step budget; `McpRegexCharSet` holds code-point ranges and general categories); `McpSchemaPattern` is gone; `McpSchemaResource.IsDraft07` gives each embedded resource its own dialect and `McpSchemaDocument.IsDraft07` follows the resource being evaluated; `McpJsonNumber` compares numbers exactly; `McpRateLimits` (public, `RateLimits` on every server) with `McpRateLimiter`/`McpTokenBucket` limit tool calls, completions, and log messages per `McpSessionState.RateLimitKey`; stream clients keep `_RequestedProtocolVersion`, complete calls with `RunContinuationsAsynchronously`, and a receive loop stopped by its own token leaves `_IsConnected` alone; held-back progress is flushed before the response (`McpInFlightRequest.FlushProgressAsync`, `ProgressTracker.TakePending`); the `-32602` missing-version rule applies to requests only; sessions with requests in flight never expire. Since v2.1.12: a rejected request whose cancellation arrived gets no response (`McpSessionState.WasCancelledBeforeStart`, and the same check in `ClientRequestDispatcher.DispatchAsync`); clients fail pending calls with `IOException` when the connection drops and send cancellations only on the connection generation the call used (`_ConnectionGeneration`); `McpClient.Shutdown` stops a live server process even after the connection ended; a failed `InitializeAsync` disconnects; `McpHttpClient` keeps `_RequestedProtocolVersion`; `McpHttpServer` marks activity when a request ends, scales the GET heartbeat to the session timeout, keys each session's rate limits by `session|id`, omits `id` in errors for rejected notifications, and re-checks sessions before expiring them; sessions read the live `McpRateLimits` and the log limit uses the endpoint's keyed limiter; the regex budget is 10M + 200 per character and an exhausted match sets the validation budget to -1; `McpRegexParser` limits nesting to 500 and follows ECMA-262 identifier rules for group names; `McpSchemaDocument.TryResolvePointer` switches to embedded resources along the pointer; `McpJsonNumber` uses `BigInteger` exponents and gives `uniqueItems` a canonical form; `RpcParameters.FromObject` keeps a `JsonElement`'s raw text; unpaired surrogates fail input validation. Since v2.1.13: early-cancel memory is gone (a cancellation for an unknown ID is ignored on servers and clients); batch element IDs are reserved in `McpMessageProcessor.ProcessAsync` and finished when the batch response is assembled (`HandleAndSerializeAsync(..., deferFinish: true)`, `ClientRequestDispatcher.DispatchBatchAsync`), so a cancellation read meanwhile drops those responses; `McpHttpServer.WriteJsonRpcErrorAsync` omits a null id and `RequestIdOf` reads it only from requests; rate-limit keys are the client (the session keeps its `initialize` key; `tcp|address`, `ws|principal|address`); `ClientConnection.Enqueue` is not activity; `McpHttpClient` recovers the session after a 404 on `notifications/cancelled` without resending it; WebSocket receive loops enforce `MaxMessageSize` per message (close 1009) with a buffer of at most 64 KiB; clients clear `InitializeResult` on connect and handshake start; `McpEndpoint.ValidateInputResponses` checks MRTR input responses, `EnsureValidText` rejects unpaired surrogates anywhere in tool arguments, and `ParseParams` maps unreadable text to `-32602`; `McpMessageProcessor.FinishStatelessResponse` refuses input-required results outside `tools/call`, `resources/read`, and `prompts/get`; `McpProtocolException(-32021)` defaults its data to `requiredCapabilities`; `McpHeaderParameters` accepts exponent forms; `McpJsonNumber` keeps significant digits as text (linear parsing and comparison, hexadecimal canonical exponent, divide-and-conquer exponent parsing); `McpUriTemplate` checks `:n` prefixes on decoded values, in query expressions too, and rejects prefix plus explode; the regex engine supports ES2025 modifiers (`(?ims-ims:...)`; `i` uses the generated `McpRegexCaseFolding` table, Unicode 16.0 simple case folding) and duplicate named groups in different alternatives, accepts exactly 500 nested groups, and budgets `MaxSteps` + `StepsPerInputCharacter` * n + min(`QuadraticStepsPerInputCharacter` * n², `MaxQuadraticSteps`) with loop scans and backreference comparisons counted as steps. The v2.1.13 review closeout added: `subscriptions/listen` (`McpSubscriptions` on `McpEndpoint`, one `McpSubscription` per stream; `McpServerNotifications` feeds list changes and resource updates to it; `CloseAllAndWait` on server stop; `McpHttpClient.ListenAsync` with `McpSubscriptionFilter`); `MaxMessageSize` on `JsonRpcServer`/`JsonRpcClient`/`McpServer`/`McpClient`/`McpHttpServer`/`McpHttpClient` (`Core/BoundedLineReader` for newline framing, LF-only for JSON and CR/LF/CRLF for SSE; `MessageFraming.ReadMessageAsync(..., maxMessageSize)`; `Core/MessageTooLargeException` gives HTTP 413); `McpHttpServer.MaxSessions`/`MaxSessionsPerClient`/`ClientIdentifier` (`_TerminatedSessions` is gone); `McpMessageProcessor.SerializeError`/`OmitsUnreadableErrorId` (null id before 2025-11-25, omitted from then on; `RevisionOfRequest` on HTTP) and `FinishStatelessError` (required data for -32021/-32022, reserved codes to -32603); `FinishStatelessResponse` checks handler `resultType`s; `McpEndpoint.FilterInputResponses` (schema checks for recognized results, unrecognized ignored, stateless only); `Core/ClientBatch` answers empty and invalid server batches; binary WebSocket messages close with 1003; `McpSchemaValidator` shares one pattern step pool per value (`[ThreadStatic] _PatternStepsLeft`); `McpJsonNumber` rejects exponents over 1,000 digits (`MaxExponentDigits`, `MaxDivisorDigits`) and uses `UInt128` for small `multipleOf` divisors; `Core/JsonLimits` sets 256-level parsing. Since v2.2.0 (telemetry, see `TELEMETRY.md`): the library emits through the BCL only, on a `Meter` and `ActivitySource` both named `Voltaic` (no OpenTelemetry/Radiant/exporter dependency). Public surface: `VoltaicTelemetry` (`Enabled`, `PropagateTraceContext`, `Version`) and `VoltaicTelemetryNames` (every meter, instrument, span, attribute name and well-known value; the single constants class). Internals: `Core/VoltaicInstruments` (all instruments, best-effort recording helpers, bounded label helpers such as `ServerMethodLabel`/`CodeLabel`/`ErrorTypeOf`, observable gauges for build info, session capacity, push last success; `EnsureCreated()` is called from server/client/endpoint constructors so instruments exist at startup), `Core/VoltaicOperation` (span + duration histogram + in-flight counter; `Start` returns null when nothing listens; `Fail`/`FailCall`/`SetError`/`SetOutcome`; `StartClientCall`, `StartConnect`, `StartSpan`), `Core/VoltaicTraceContext` (W3C `traceparent` via `DistributedContextPropagator.Current`: HTTP headers, MCP `params._meta` on stream clients via `InjectIntoMeta`, `RunDetached` for receive loops), `Core/HttpListenerTelemetry` (HTTP layer of `McpHttpServer`/`A2AHttpServer`, route templates only), `Mcp/McpToolCallTelemetry` (tool outcome and `validate_input`/`execute`/`validate_output` stages), `A2A/A2ATelemetry` (REST route templates, gRPC method names). `McpMessageProcessor` takes a transport label and opens the server span for every MCP transport; stream transports never inherit `Activity.Current` from server start. Metric labels must stay bounded (unknown methods/tools are `_OTHER`, no IDs or paths); spans never carry payloads, exception messages, or MCP session IDs. When adding a code path, add its metric and span through these helpers and list it in `TELEMETRY.md`. `McpRegexMatcher.RunNested` continues deeply nested lookarounds on a 16 MiB thread when `RuntimeHelpers.TryEnsureSufficientExecutionStack` fails (macOS thread-pool stacks overflowed at 500 levels). Since v2.3.0 (Native AOT, see the README "Native AOT and trimming" section): `Voltaic.csproj` sets `IsAotCompatible` and makes the IL2026/IL3050 family build errors, so never call reflection-based `JsonSerializer` overloads, `JsonArray.Add<T>`, `Enum.GetValues(Type)`, or other `RequiresUnreferencedCode`/`RequiresDynamicCode` APIs in library code. Serialize through the internal `Core/VoltaicJsonSerializer` (same shapes as `JsonSerializer`; it takes metadata from the options' resolver, and null options mean `JsonLimits.Plain`). Every Voltaic option set (`JsonLimits.Serializer`, `JsonLimits.Plain`, `A2AJson.DefaultOptions`) uses `Core/VoltaicTypeInfoResolver` (the internal `Core/VoltaicJsonContext`, metadata mode, then application resolvers from the public `VoltaicJson.AddTypeInfoResolver`, then reflection only while `JsonSerializer.IsReflectionEnabledByDefault`). Every new model, and every type Voltaic passes as `object`, needs a `[JsonSerializable]` entry in `VoltaicJsonContext` (members the generator must see may not be private); `Json.TypeInfo.EveryVoltaicModelIsSourceGenerated` fails otherwise. Never build anonymous objects for JSON in library code: use `Dictionary<string, object?>` (add null-valued entries only where an anonymous member would have been written), `Core/JsonEmptyObject.Instance` for `{}`, or a model. `src/Test.Aot` (in the solution; `JsonSerializerIsReflectionEnabledByDefault=false`, `PublishAot`) is the Native AOT smoke test: `dotnet publish src/Test.Aot/Test.Aot.csproj -c Release -f net10.0 -r <rid>` and run the binary (exit code 0), or `dotnet run` it for the same checks under the JIT; run it for both frameworks before a release. CI runs on every commit to any branch and every pull request, on ubuntu, windows, and macos for net8.0 and net10.0: `.github/workflows/tests.yml` (build, then the console, xUnit, and NUnit runners and `Test.Aot` under the JIT) and `.github/workflows/native-aot.yml` (publish `Test.Aot` for linux-x64, win-x64, and osx-arm64 and run the binary). Keep tests deterministic on all three platforms. macOS test notes: the managed `HttpListener` binds `localhost` to `::1` only (`RawSocketRequests` retries the other loopback family on refusal), and the .NET host keeps a duplicate of stdout on macOS and Linux (Test.McpServer `--close-stdout` closes every descriptor on the same pipe: by `fstat` device and inode on macOS, by `/proc/self/fd` link target on Linux). Since v2.4.0: `McpHttpClient(HttpMessageHandler, bool disposeHandler = true)` and `McpWebsocketsClient(HttpMessageHandler, bool disposeHandler = true)` take a caller-supplied transport (the WebSocket client wraps it in an `HttpMessageInvoker` for `ClientWebSocket.ConnectAsync`) so applications can refuse redirects and check the connected address (SSRF, DNS rebinding); Voltaic never changes the handler settings, every request of `McpHttpClient` must go through its single `_HttpClient`, and the parameterless constructors are unchanged (`Security.ClientHandler` suite, `RecordingHttpHandler`, `CannedHttpPeer`). Test fixtures: `McpMatrixFixture` (also linked into Test.McpServer, `--matrix`), the `IMcpRawChannel` channels (`McpRawStreamChannel`, `McpRawWebSocketChannel`, `McpRawHttpChannel`), and `Mcp.RevisionMatrix` run one core scenario per revision and transport. Since v2.6.0: `UnknownToolHandler` (on `McpEndpoint` and all four servers) answers `tools/call` for unregistered names with an `McpUnknownToolCall`; null keeps the exact `-32602` text, the handler takes a `tools` rate-limit permit first, and the telemetry outcome is `unknown_tool` (`Mcp.UnknownTool` suite, `Test.McpServer --matrix-unknown-tools`). `A2AHttpServer` (shared by `A2AGrpcServer`) applies, saves, and announces one task's events under a per-task gate (`A2ATaskGates`/`A2ATaskGate`; never hold it while agent code runs), ignores events for terminal tasks, and ends every stream after the terminal event (`A2AHttpServer.Streams.cs`); streaming and `returnImmediately` handlers run on the server's lifetime (`ServerLifetime`, `HostToken` for gRPC), never on the request's token. `A2AVersionCheck` runs on every operation, after authentication; `A2ACardCaching` builds the card's `ETag`/`Cache-Control`; `MaxRequestBodySize` gives 413 or gRPC status 8; `A2AGrpcWire.ErrorDetails.cs` carries supported versions in `grpc-status-details-bin` (`Protos/status.proto`); `AgentCardSignatureJsonConverter` keeps `Header` a JSON object on the wire. `A2ABindingFixture` runs one A2A scenario on all three bindings (`A2A.Streams`, `A2A.Version`, `A2A.Limits`). Since v2.7.0: the A2A engine is `A2AEndpoint` (partials `.Http`, `.Operations`, `.Streams`, `.PushNotifications`), which does no networking; `A2AHttpServer` and `A2AGrpcServer` are thin hosts over it (`Endpoint`; their single-agent properties throw `InvalidOperationException` when the endpoint has a resolver). Every operation resolves an `A2AAgentCall` (agent plus `A2ACallContext`) once through `IA2AAgentResolver`, and tasks, gates, subscriptions, and deliveries are keyed by agent, tenant, and task. `IA2ATaskStore` has overloads with `A2ACallContext` (default implementations call the old ones; the engine calls only the new ones) and `ClaimMessageAsync`/`ReleaseMessageAsync`; `InMemoryA2ATaskStore` scopes by agent, tenant, and principal. A null context means the host, or the caller of the running handler (`A2ACallerContext`). `A2ARestRoute` holds every REST route, including `/{tenant}/...`, and the telemetry templates. `A2AEventStream` writes SSE. Card signing: `JsonCanonicalizer` (RFC 8785), `A2ACardCanonicalizer` with the presence table in `A2ACardField` (update it when `a2a.proto` changes), `A2ACardSigner`, `A2ACardVerifier`, `A2AJsonWebKey` (public parts only), `A2ATrustedCardKeys`, `A2AJwksCardKeyResolver`. `SecurityRequirementJsonConverter` writes `{"list": [...]}` and reads the old bare array. `OutboundAddressPolicy` replaced `A2AWebhookAddressPolicy`. `A2AGrpcWire` sends and reads an `ErrorInfo` for every A2A error. `McpHttpServer`, `McpWebsocketsServer`, `JsonRpcServer`, and `McpTcpServer` throw from `StartAsync` when they cannot listen. Tests: `A2AHostFixture`/`A2ATestCaller` run a scenario on four hosts (`Test.Shared` references ASP.NET Core; the library must not), suites `A2A.Hosts`, `A2A.Isolation`, `A2A.Deduplication`, `A2A.CardSigning`, `A2A.PushDelivery`, `Security.AddressPolicy`, `Server.Start`.

## Solution Structure

- **Voltaic** (src/Voltaic/): Core library containing JSON-RPC 2.0, MCP, and A2A protocol implementation
  - `JsonRpcRequest.cs`: Request message model
  - `JsonRpcResponse.cs`: Response message model
  - `JsonRpcError.cs`: Error object with standard JSON-RPC error codes
  - `JsonRpcServer.cs`: TCP-based server implementation with JsonRpcServer class
  - `JsonRpcClient.cs`: TCP-based client implementation with JsonRpcClient class
  - `MessageFraming.cs`: LSP-style message framing utilities (internal static class)
- `McpEndpoint.cs`: Shared MCP dispatcher for tools, resources, prompts, completions, capabilities, schema validation, and utility methods
- `Mcp*Models.cs`: Typed MCP protocol models for capabilities, content, resources, prompts, completions, and utilities
- `A2A*`: A2A Agent Cards, models, JSON-RPC/HTTP+JSON/gRPC clients and servers, task store/projection, SSE helpers, protobuf wire helpers, and protocol errors
- **Test.Shared** (src/Test.Shared/): Touchstone descriptors and public API coverage matrix (`TelemetrySuites` + `TelemetryCapture` prove telemetry with in-memory `MeterListener`/`ActivityListener`)
- **Test.Automated** (src/Test.Automated/): Touchstone console runner
- **Test.Aot** (src/Test.Aot/): Native AOT smoke test across every transport (publish with `-r <rid>` and run; exit code 0 on success)
- **Test.Xunit** / **Test.Nunit**: Touchstone adapter projects for `dotnet test`
- **Sample.McpServer**: Copyable MCP sample with tools, resources, prompts, and completions
- **Sample.A2AAspNetCore**: `A2AEndpoint` in ASP.NET Core with two signed agents and per-caller tasks
- **Sample.A2AServer**: Copyable A2A sample with Agent Card, JSON-RPC, HTTP+JSON, gRPC, streaming, push config, and extended card support
- **Test.JsonRpc***, **Test.Mcp***, **Test.A2AServer**, **Test.A2AClient**: Manual and transport-specific sample/test applications

Namespace layout:
- `Voltaic.Core`: JSON-RPC, TCP framing, connection, shared auth/error helpers
- `Voltaic.Mcp`: MCP clients, servers, protocol models, and endpoint helpers
- `Voltaic.A2A`: A2A clients, servers, protocol models, task helpers, and Agent Card discovery

## Build Commands

```bash
# Build entire solution
dotnet build src/Voltaic.sln

# Build specific project
dotnet build src/Voltaic/Voltaic.csproj
dotnet build src/Sample.McpServer/Sample.McpServer.csproj
dotnet build src/Sample.A2AServer/Sample.A2AServer.csproj
dotnet build src/Test.A2AServer/Test.A2AServer.csproj

# Build for release
dotnet build src/Voltaic.sln -c Release

# Release package
dotnet pack src/Voltaic/Voltaic.csproj -c Release
```

## Running Tests

```bash
# Run Touchstone console suites
dotnet run --project src/Test.Automated/Test.Automated.csproj -c Release --framework net8.0
dotnet run --project src/Test.Automated/Test.Automated.csproj -c Release --framework net10.0

# Export JSON results
dotnet run --project src/Test.Automated/Test.Automated.csproj -c Release --framework net8.0 -- --results artifacts/test-results/voltaic-touchstone.json

# Run adapter-backed tests
dotnet test src/Test.Xunit/Test.Xunit.csproj -c Release --framework net8.0
dotnet test src/Test.Xunit/Test.Xunit.csproj -c Release --framework net10.0
dotnet test src/Test.Nunit/Test.Nunit.csproj -c Release --framework net8.0
dotnet test src/Test.Nunit/Test.Nunit.csproj -c Release --framework net10.0

# The shared suite currently projects 1089 deterministic cases through the console, xUnit, and NUnit runners.
```

## Running Interactive Test Applications

```bash
# Start JSON-RPC TCP server/client examples
dotnet run --project src/Test.JsonRpcServer/Test.JsonRpcServer.csproj -- 8080
dotnet run --project src/Test.JsonRpcClient/Test.JsonRpcClient.csproj -- 8080

# Start MCP HTTP examples
dotnet run --project src/Test.McpHttpServer/Test.McpHttpServer.csproj -- 8080
dotnet run --project src/Test.McpHttpClient/Test.McpHttpClient.csproj -- 8080

# Start the combined MCP sample server
dotnet run --project src/Sample.McpServer/Sample.McpServer.csproj

# Start the A2A sample server and manual client
# A2A servers use the selected port for JSON-RPC/HTTP+JSON and port + 1 for gRPC.
dotnet run --project src/Sample.A2AServer/Sample.A2AServer.csproj -- 8080
dotnet run --project src/Test.A2AServer/Test.A2AServer.csproj -- 8080
dotnet run --project src/Test.A2AClient/Test.A2AClient.csproj -- http://localhost:8080 "hello from A2A"
```

## Architecture Notes

### JSON-RPC Protocol Implementation

The implementation follows JSON-RPC 2.0 specification:
- **Requests** have an optional `id` field - when omitted, they become notifications (no response expected)
- **Responses** must include the matching `id` from the request
- **Built-in error codes** are provided via static factory methods in `JsonRpcError`

### Server Architecture (JsonRpcServer.cs)

- Implements `IDisposable` for proper resource cleanup
- Uses `TcpListener` to accept connections on a specified port
- Maintains concurrent connections in a `ConcurrentDictionary<string, ClientConnection>`
- Each client is assigned a unique ID (`client_1`, `client_2`, etc.)
- Methods are registered via `RegisterMethod(name, handler)` with both sync (`Func<RpcParameters?, object>`) and async (`Func<RpcParameters?, Task<object>>`) overloads. Sync handlers are wrapped internally via `Task.FromResult()`.
- Optional diagnostic methods (`includeDiagnosticMethods: true`, default `false`): `ping` (returns `"pong"`), `echo`, `getTime`, `add`
- Supports broadcasting notifications to all connected clients via `BroadcastNotificationAsync()`
- Responses are only sent for requests with an `id` (not for notifications)
- Server can be stopped gracefully with `Stop()` method which disconnects all clients

### Client Architecture (JsonRpcClient.cs)

- Implements `IDisposable` for proper resource cleanup
- Uses `TcpClient` to connect to server via `ConnectAsync(host, port)`
- Maintains pending requests in `ConcurrentDictionary<object, TaskCompletionSource<JsonRpcResponse>>`
- Request IDs are integers generated by `Interlocked.Increment` (thread-safe)
- Response matching handles `JsonElement` wrapping of numeric IDs
- Background receive loop processes responses and notifications
- Two call methods: `CallAsync<T>()` for typed responses and `CallAsync()` for object responses
- `NotifyAsync()` sends notifications without expecting responses
- Notifications from server trigger `NotificationReceived` event
- Connection status available via `IsConnected` property
- Supports configurable timeouts for requests (default 30 seconds)
- Use `Disconnect()` or `Dispose()` to cleanly close connection

### Key Implementation Details

1. **ID Handling**: The client uses integer IDs but must handle them as `JsonElement` when deserializing responses. The `ProcessResponse` method (JsonRpcClient.cs:89-133) extracts the integer value from `JsonElement` for dictionary lookups.

2. **Namespace Usage**: When working with the library:
   - Use `using Voltaic.Core;` for JSON-RPC and shared core types
   - Use `using Voltaic.Mcp;` for MCP types
   - Use `using Voltaic.A2A;` for A2A types

3. **Connection Management**:
   - Server handles disconnections in `HandleClientAsync` finally block (JsonRpcServer.cs:137-142)
   - Client maintains `isConnected` flag synchronized with connection state
   - Pending requests are cancelled on disconnect

4. **Method Registration**: Server methods receive `JsonElement?` parameters and must use `TryGetProperty()` to extract typed values safely.

5. **Message Framing**: The `MessageFraming` class (internal static) provides LSP-style message framing:
   - Format: `Content-Length: {size}\r\n\r\n{json_body}`
   - `ReadFrameAsync()` handles partial reads, buffering, and multiple messages and returns a `MessageFrameReadResult` (`Message`, `Buffer`, `NewOffset`, `NewCount`)
   - `ReadMessageAsync()` is `[Obsolete]`: it wraps `ReadFrameAsync()` and returns the same values as a tuple, the only tuple left in the library; remove it in the next major version and do not call it from library code (the `MessageFraming.ReadMessage` case is its only test, under `#pragma warning disable CS0618`)
   - `WriteMessageAsync()` frames messages with Content-Length header
   - Supports optional Content-Type header
   - Note: Currently uses tuples for return values (should be refactored per coding standards)

## Package Information

The Voltaic library is configured for NuGet package generation:
- Author: Joel Christner
- Target frameworks: .NET 8.0 and .NET 10.0
- `GeneratePackageOnBuild` is enabled

## Coding Standards and Style Guidelines

**THESE RULES MUST BE FOLLOWED STRICTLY**

### Namespace and Using Statements

- Namespace declaration must always be at the top of the file
- Using statements must be contained INSIDE the namespace block
- All Microsoft and standard system library usings must be first, in alphabetical order
- Other using statements follow, also in alphabetical order

Example:
```csharp
namespace Voltaic.Core
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using ThirdPartyLib;
}
```

### Documentation Requirements

- All public members, constructors, and public methods MUST have XML documentation comments
- NO code documentation should be applied to private members or private methods
- Document nullability in XML comments
- Document thread safety guarantees in XML comments
- Document which exceptions public methods can throw using `/// <exception>` tags
- Document default values, minimum values, and maximum values where appropriate
- Specify what different values mean or what effect they may have

### Member Naming and Declaration

- Private class member variable names MUST start with an underscore and then be Pascal cased
  - Correct: `_FooBar`, `_TcpClient`, `_IsConnected`
  - Incorrect: `_fooBar`, `fooBar`, `tcpClient`
- All public members should have explicit getters and setters using backing variables when value requires range or null validation
- Do NOT use `var` when defining variables - use the actual type explicitly
  - Correct: `List<string> items = new List<string>();`
  - Incorrect: `var items = new List<string>();`
- Avoid using constant values for things that developers may later want to configure
  - Instead use a public member with a backing private member set to a reasonable default

### Type Usage and Patterns

- **Do NOT use tuples unless absolutely necessary** - they are strongly discouraged
- Use specific exception types rather than generic `Exception`
- Always include meaningful error messages with context
- Consider using custom exception types for domain-specific errors
- Use exception filters when appropriate: `catch (SqlException ex) when (ex.Number == 2601)`
- Use nullable reference types (ensure `<Nullable>enable</Nullable>` in project files)
- Validate input parameters with guard clauses at method start
- Use `ArgumentNullException.ThrowIfNull()` for .NET 6+ or manual null checks
- Consider using the Result pattern or Option/Maybe types for methods that can fail
- Proactively identify and eliminate any situations in code where null might cause exceptions

### Asynchronous Programming

- Async calls should use `.ConfigureAwait(false)` where appropriate
- Every async method should accept a `CancellationToken` as an input parameter, unless:
  - The class has a `CancellationToken` as a class member, OR
  - The class has a `CancellationTokenSource` as a class member
- Async calls should check whether cancellation has been requested at appropriate places using `token.ThrowIfCancellationRequested()` or checking `token.IsCancellationRequested`
- When implementing a method that returns an `IEnumerable`, also create an async variant that includes a `CancellationToken`

### Resource Management

- Implement `IDisposable`/`IAsyncDisposable` when holding unmanaged resources or disposable objects
- Use `using` statements or `using` declarations for `IDisposable` objects
- Follow the full Dispose pattern with `protected virtual void Dispose(bool disposing)`
- Always call `base.Dispose()` in derived classes

### Thread Safety

- Use `Interlocked` operations for simple atomic operations
- Prefer `ReaderWriterLockSlim` over `lock` for read-heavy scenarios

### LINQ and Collections

- Prefer LINQ methods over manual loops when readability is not compromised
- Use `.Any()` instead of `.Count() > 0` for existence checks
- Be aware of multiple enumeration issues - consider `.ToList()` when needed
- Use `.FirstOrDefault()` with null checks rather than `.First()` when element might not exist

### File Organization

- Limit each file to containing exactly one class OR exactly one enum
- Do NOT nest multiple classes or multiple enums in a single file
- Regions for Public-Members, Private-Members, Constructors-and-Factories, Public-Methods, and Private-Methods are NOT required for small files under 500 lines

### Library Code Restrictions

- **Ensure NO `Console.WriteLine` statements are added to library code**
- Use logging abstractions, events, or delegates instead for library diagnostic output
- Sample and test applications under `src/Test.*` and `src/Sample.*` may use console output freely

### SQL and External Dependencies

- If manual SQL string construction is present, there is likely a good reason - assume it's intentional
- Do not make assumptions about class members or methods on opaque classes - ask for implementation details

### Documentation and Maintenance

- If a README exists, analyze it and ensure it is accurate
- `COMPATIBILITY.md` is the per-revision MCP compatibility matrix (transports, remaining violations, relaxations, optional features); update it with every release after the specification review
- Compile the code and ensure it is free of errors and warnings to the best of your ability

## Current Code Status

**Note**: Some existing code in the repository does not yet fully conform to these standards:
- Private member names in `JsonRpcClient.cs` and `JsonRpcServer.cs` use camelCase (e.g., `tcpClient`, `stream`) instead of PascalCase with underscore prefix (e.g., `_TcpClient`, `_Stream`)
- `MessageFraming.ReadMessageAsync` (obsolete) still returns a tuple for compatibility; use `ReadFrameAsync` instead
- Some uses of `var` exist in the codebase that should be replaced with explicit types

When modifying existing code, update it to follow these standards. When creating new code, strictly adhere to all standards from the start.
