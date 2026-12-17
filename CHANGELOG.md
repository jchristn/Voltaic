# Changelog

## v2.7.0
Host A2A agents inside any web server, serve several agents and tenants, keep callers' tasks apart, and sign and verify Agent Cards. MCP and JSON-RPC servers report a failed start. Existing code compiles and existing binaries load, but some servers will behave differently: [UPGRADING.md](UPGRADING.md#upgrading-to-v270) lists every change.

### A2A hosting
- `A2AEndpoint` serves Agent Cards, JSON-RPC, and HTTP+JSON without a listener. `HandleAsync` takes an `A2AEndpointRequest` and returns an `A2AEndpointResponse` with a body or a stream of events, so any web server can host it. `A2AHttpServer` and `A2AGrpcServer` now run on it, expose it as `Endpoint`, and have a constructor that takes one, so several servers can share their tasks. See the README's [Hosting A2A in your own web server](README.md#hosting-a2a-in-your-own-web-server).
- Several agents on one endpoint: `A2AAgent`, `A2AAgentRegistry`, `IA2AAgentResolver`, and `AgentsPath`. `A2AAgent.ExtendedCardSelector` chooses the extended card per caller.
- Tenants: every HTTP+JSON route also exists as `/{tenant}/...`, and the `tenant` field is read on every binding. `A2AHttpJsonClient` puts a request's `Tenant` in the path.
- `A2ACallContext` (caller, tenant, agent, binding, version, headers) reaches agents as `A2ARequestContext.Call`, and task stores through new overloads on `IA2ATaskStore`. Stores written for earlier versions keep working.
- `InMemoryA2ATaskStore` keeps the tasks of different principals apart (`ScopeToPrincipal`, default true). A task the caller may not see looks exactly like one that does not exist.
- `DeduplicateMessages` (default false) runs a repeated `messageId` once and returns the first task.

### A2A Agent Cards
- `A2ACardSigner` signs cards with ES256, ES384, ES512, RS256, or PS256, from a key or through a signing function. `A2ACardVerifier` verifies them with keys from `A2ATrustedCardKeys`, `A2AJwksCardKeyResolver`, or your own `IA2ACardKeyResolver`. `A2AJsonWebKeySet` publishes public keys. See [Signed Agent Cards](README.md#signed-agent-cards).
- `A2ACardCanonicalizer` gives the bytes a card signature covers, and `JsonCanonicalizer` in `Voltaic.Core` implements RFC 8785 for any JSON.
- `A2ACardResolver.FetchAgentCardAsync` returns the card with its raw JSON, `ETag`, and expiry, and makes conditional requests.
- `SecurityRequirement` is written in the specification's form (`{"schemes":{"oauth":{"list":["read"]}}}`), so official SDKs can read cards that have security requirements. The earlier bare array is still read.

### Push notifications and outbound connections
- `OutboundAddressPolicy` in `Voltaic.Core` refuses connections to addresses that are not public, with allowed and blocked ranges. `CreateHandler()` works with every HTTP and WebSocket client of Voltaic and checks the address it connects to. See [Refusing internal addresses](README.md#refusing-internal-addresses).
- Push delivery uses it (`PushNotificationAddressPolicy`). It also refuses documentation, benchmarking, and reserved ranges, and IPv6 addresses that stand for a refused IPv4 address.
- `IA2APushConfigStore` keeps webhook configurations across restarts, `PushNotificationRequestHook` can sign each delivery, and `PushNotificationAttempted` reports every attempt. Deliveries carry a stable ID in `X-A2A-Notification-Id`.

### Fixed
- `McpHttpServer`, `McpWebsocketsServer`, `McpTcpServer`, and `JsonRpcServer` throw from `StartAsync` when they cannot listen, for example because the port is taken. They used to log the error and return as if the server had run and stopped. Starting an `McpHttpServer` or `McpWebsocketsServer` that is already running throws `InvalidOperationException` and leaves it running.
- Canceling an A2A client stream that is waiting for an event ends at once on `A2AClient` and `A2AHttpJsonClient`. It used to wait for the next event.
- A2A request parameters that cannot be read are `InvalidParams` (HTTP 400, `-32602`). They used to be internal errors.
- gRPC errors carry the A2A error code in `grpc-status-details-bin`, so `A2AGrpcClient` can tell apart errors that share a status, such as `TaskNotCancelable` and `UnsupportedOperation`.

### Tests
- New suites `A2A.Hosts`, `A2A.Isolation`, `A2A.Deduplication`, `A2A.CardSigning`, `A2A.PushDelivery`, `Security.AddressPolicy`, and `Server.Start`. The A2A suites run over `A2AHttpServer`, `A2AGrpcServer`, an endpoint without a server, and ASP.NET Core. 1089 cases pass on net8.0 and net10.0 through the console, xUnit, and NUnit runners.
- Card signatures are checked against the official A2A Python SDK 1.1.5 in both directions.
- New sample `Sample.A2AAspNetCore`.

## v2.6.0
A2A 1.0 conformance fixes, and a way for MCP servers to answer calls to tools they no longer have. Existing code compiles and existing binaries load, but some A2A servers will behave differently: [UPGRADING.md](UPGRADING.md#upgrading-to-v260) lists every change.

### MCP
- `UnknownToolHandler` on `McpServer`, `McpHttpServer`, `McpTcpServer`, and `McpWebsocketsServer` answers a `tools/call` whose tool is not registered, for example to name a renamed tool's replacement. Without a handler, or when it returns null, the answer is the same `-32602` error as before. The new `McpUnknownToolCall` carries the name, arguments, protocol revision, and caller. See the README's [Answering calls to tools you no longer have](README.md#answering-calls-to-tools-you-no-longer-have).
- Calls to unregistered tools have the telemetry outcome `unknown_tool`; before, they counted as `protocol_error`.

### A2A streams and tasks
- `SubscribeToTask` streams, and `SendStreamingMessage` streams whose task another caller ends, now end after the event with the terminal state. They used to stay open until the client gave up.
- Events of one task are applied, saved, and announced one at a time, so a subscriber cannot miss or repeat an event while it joins, and a cancel cannot be overwritten by a handler that is still running. Events for a task that is already terminal are ignored and logged.
- A streaming client that disconnects no longer stops its task's events from being saved. The handler keeps running and the client can subscribe again.
- `returnImmediately` works over gRPC. The handler used to be canceled when the call returned.
- A handler that throws during a streaming send leaves the task failed. It used to stay in its last state.
- HTTP+JSON streams that fail before their first event answer with an error status and body. They used to send an open 200 response that never ended. `GET /tasks/{id}:subscribe`, the method the specification defines, works; it used to answer 404.
- A card with `capabilities.streaming: false` refuses streaming operations with `UnsupportedOperation`.
- `A2AClient` raises the error when a server answers a streaming request with a plain JSON-RPC error. It used to return an empty stream.

### A2A versions, limits, and cards
- A request for an unsupported `A2A-Version` is refused with `VersionNotSupported` on every operation and binding: `-32009` in JSON-RPC, HTTP 400 in HTTP+JSON, and `FAILED_PRECONDITION` with `grpc-status-details-bin` on gRPC. New: `A2AProtocol.SupportedVersions`, `A2AProtocolException.SupportedVersions`, and `RequireVersionHeader` (default false) on both servers.
- `MaxRequestBodySize` on both servers (default 16 MiB). A larger body gets HTTP 413, or `RESOURCE_EXHAUSTED` on gRPC.
- The public Agent Card is sent with an `ETag` and `Cache-Control` (`AgentCardMaxAge`, default 5 minutes), and a matching `If-None-Match` gets 304. The extended card is sent with `private, no-store`.
- `AgentCardSignature.Header` is a JSON object on the wire, as the specification defines, so cards signed by other implementations can be read. The property is still a string holding JSON text, and the string form older versions wrote is still read.
- `A2AHttpServer` forgets a webhook's delivery queue once it is empty; it used to keep one entry per webhook for its lifetime.
- `A2AGrpcServer.Log` also reports background work: ignored events, handler failures after a call has returned, and push deliveries.

### Tests
- New suites `Mcp.UnknownTool` (16 cases), `A2A.Streams` (37), `A2A.Version` (13), and `A2A.Limits` (10). The A2A suites run over JSON-RPC, HTTP+JSON, and gRPC. 960 cases pass on net8.0 and net10.0 through the console, xUnit, and NUnit runners.
- Test servers get ports that are free on both loopback addresses, so another process on `::1` cannot answer a test's requests.
- The PROXY protocol suite reads a framed reply to its end; it could fail when the header and body arrived separately.
- `Test.Aot` covers the unknown-tool handler; 81 of 81 checks pass as native binaries on net8.0 and net10.0 (osx-arm64).
- Checked against the official A2A Python SDK 1.1.5 as client (all three bindings) and server (JSON-RPC and HTTP+JSON), and the official MCP Python SDK 2.2.0 for the unknown-tool handler.

## v2.5.0
PROXY protocol v2 on the TCP servers, so `JsonRpcServer` and `McpTcpServer` behind a TCP load balancer see each client's real address. Off by default; adds API only, and existing code behaves exactly as before. See the README's [Behind a TCP load balancer](README.md#behind-a-tcp-load-balancer-proxy-protocol-v2).

### Added
- `JsonRpcServer.ProxyProtocol` (`ProxyProtocolSettings`: `Enabled`, `TrustedProxies` as addresses or CIDR ranges, `HeaderTimeoutMs`), inherited by `McpTcpServer`. A connection from a trusted peer may start with a binary v2 header; a `PROXY` header's source address becomes the client's address. Untrusted peers are never inspected, a trusted peer without a header is a direct client, a `LOCAL` header keeps the socket address, and a malformed or incomplete header closes the connection before `ClientConnected`.
- `ClientConnection.RemoteEndPoint` (the client's address: from the header, or the socket) and `ClientConnection.ProxyHeader` (the parsed header with its destination address and TLVs).
- New public types: `ProxyProtocolSettings`, `ProxyProtocolReader`, `ProxyProtocolHeader`, `ProxyProtocolTlv`, `ProxyProtocolCommandEnum`, `ProxyProtocolReadResult`, `ProxyProtocolException`.

### Changed
- `McpTcpServer` keys its per-address rate limits on `ClientConnection.RemoteEndPoint`, so clients behind a load balancer that sends PROXY headers no longer share one limit.

### Tests
- New `ProxyProtocol` suite (12 cases, tag `proxy-protocol`): TCP4, TCP6, `LOCAL`, and malformed headers; trusted-peer matching; the reader stopping at the header end; `JsonRpcServer` with Content-Length framing and `McpTcpServer` with a split header and newline framing; off by default; untrusted peers; a trusted peer without a header; malformed and incomplete headers closing the connection.

## v2.4.1
- NuGet packaging fixes.

## v2.4.0
Lets applications supply the HTTP transport of the MCP HTTP and WebSocket clients, so a client pointed at a URL from someone the application does not fully trust cannot be steered to an internal address (for example a cloud metadata service) by a redirect or by DNS rebinding. Adds API only: existing code compiles and behaves exactly as before. See the README's [Supplying the HTTP handler](README.md#supplying-the-http-handler-connecting-to-untrusted-urls).

### Added
- `McpHttpClient(HttpMessageHandler handler, bool disposeHandler = true)`. Every request the client sends goes through the handler: the JSON-RPC POSTs (Streamable HTTP and legacy `/rpc`), the SSE GET (`/mcp` and `/events`), stateless (`2026-07-28`) calls, `subscriptions/listen`, replies to server requests, session DELETE, and reconnects. Voltaic still owns the `HttpClient` around the handler, so `SetRequestHeader` never affects other users of a shared handler.
- `McpWebsocketsClient(HttpMessageHandler handler, bool disposeHandler = true)`. Every WebSocket upgrade request, including reconnects, goes through the handler (`ClientWebSocket.ConnectAsync` with an `HttpMessageInvoker`); it must be a `SocketsHttpHandler` or delegating handlers over one.
- Voltaic never changes the handler's settings: redirects, proxies, certificates, and the connect callback are the caller's choice. The parameterless constructors are unchanged (the HTTP client still follows redirects).
- README: the HTTP-based clients and how each one takes a caller-supplied transport (the A2A clients already accept an `HttpClient`; the TCP clients have no redirects and take a checked IP address).

### Tests
- New `Security.ClientHandler` suite (13 cases): null handlers rejected; the handler sees every streamable, legacy, and stateless request type, the SSE GET, and the session DELETE; with `AllowAutoRedirect = false` a 302 fails the connect and the redirect target is never contacted (HTTP and WebSocket), while the parameterless constructor still follows it; a `ConnectCallback` that refuses `127.0.0.2` fails the connect with its exception as the inner exception and nothing reaches the server (HTTP and WebSocket), and the same policy connects to allowed addresses; `disposeHandler` ownership on both clients, including a handler shared across clients and reconnects.
- `Test.Aot` connects through a caller-supplied `SocketsHttpHandler` on Streamable HTTP and WebSocket; 73 of 73 checks pass as native binaries on net8.0 and net10.0 (osx-arm64).
- 870 cases pass on net8.0 and net10.0 through the console, xUnit, and NUnit runners.

## v2.3.0
Native AOT and trimming support. Applications that do not use Native AOT or trimming need no changes, and the JSON Voltaic writes is identical. See the README's [Native AOT and trimming](README.md#native-aot-and-trimming) and [UPGRADING.md](UPGRADING.md#upgrading-to-v230).

### Native AOT and trimming
- The library is `IsAotCompatible` on net8.0 and net10.0. The trimming and AOT analyzers run on every build, and their warnings are build errors (previously 287 warnings: reflection-based `System.Text.Json` calls, `JsonArray.Add<T>`, and `Enum.GetValues(Type)`).
- Every type Voltaic serializes, on every transport, comes from source-generated metadata (an internal `JsonSerializerContext`, metadata mode, so the runtime options keep applying exactly as before). The internal JSON calls go through one helper that takes metadata from the options' resolver.
- New public `VoltaicJson`: `AddTypeInfoResolver` adds an application's `JsonSerializerContext` (or any `IJsonTypeInfoResolver`) for the types it hands Voltaic as `object` or reads with `CallAsync<T>` and `RpcParameters.Deserialize<T>()`. `TypeInfoResolver` is the resolver Voltaic uses: Voltaic's metadata first, then application resolvers in the order added, then reflection while `JsonSerializer.IsReflectionEnabledByDefault` is true (the default outside Native AOT and trimming).
- `A2AJson.DefaultOptions` uses `VoltaicJson.TypeInfoResolver`.
- Anonymous objects Voltaic built itself are gone: error data (`McpProtocolException`, `McpInsufficientScopeException`, `A2AProtocolException`, resource-not-found), empty-object bodies (A2A delete and subscribe, the `logging` and `completions` capabilities, the tasks extension entry, the TCP keep-alive `ping`), the default `ToolDefinition.InputSchema`, and the diagnostic `echo`/`getTime` schemas are dictionaries or an internal empty-object type with the same JSON.
- The private `[JsonInclude]` legacy aliases on `SendMessageConfiguration`, `GetTaskPushNotificationConfigRequest`, and `DeleteTaskPushNotificationConfigRequest` are internal, so the source generator can read them; the public API is unchanged.
- A type no resolver knows (under Native AOT) fails only its own call: `-32603 Internal error`, with the type named in the server's `Log` event.

### Dependencies
- `Watson` 7.2.2 -> 7.3.0, which is itself `IsAotCompatible`; `A2AGrpcServer` runs under Native AOT.

### Tests
- New `Json.TypeInfo` suite (4 cases): `VoltaicJson` argument validation, application resolvers consulted in order and once, every exported model and every value Voltaic builds served by source-generated metadata, and an MCP TCP session that never falls back to reflection. A resolver added after Voltaic's metadata records what that metadata lacks, so a model added without metadata fails the ordinary test run.
- New `src/Test.Aot`: a Native AOT console app with its own `JsonSerializerContext` that makes real calls over JSON-RPC TCP, MCP stdio (launching itself as the server), TCP, WebSocket, Streamable HTTP, and stateless HTTP (`2026-07-28`), and A2A JSON-RPC, HTTP+JSON, SSE streaming, and gRPC, including schema `pattern` validation, error data, and an unregistered result type. Published with trimming and AOT warnings as errors; 69 of 69 checks pass as native binaries on net8.0 and net10.0 (osx-arm64).
- Source-generated and reflection metadata produce identical JSON, written and read, for every exported model under both Voltaic option sets (206 comparisons).
- 857 cases pass on net8.0 and net10.0 through the console, xUnit, and NUnit runners.

## v2.2.1
Dependency update. No public API or behavior changes.

### Dependencies
- `Google.Protobuf` 3.35.1 -> 3.36.2
- `Grpc.Tools` 2.83.0 -> 2.84.0 (build-time only)
- `Watson` 7.1.0 -> 7.2.2

### Tests
- `Touchstone.Core`, `Touchstone.Cli`, `Touchstone.XunitAdapter`, `Touchstone.NunitAdapter` 0.1.12 -> 0.2.0
- `Microsoft.NET.Test.Sdk` 18.9.0 -> 18.10.1, `NUnit3TestAdapter` 6.2.0 -> 6.3.0
- The existing 853 cases (including the gRPC, A2A, and telemetry suites that exercise Protobuf and Watson) pass on net8.0 and net10.0 through the console, xUnit, and NUnit runners.

## v2.2.0
Adds built-in observability: metrics and traces for every server, client, and protocol, with no new package dependencies. See [TELEMETRY.md](TELEMETRY.md).

### Telemetry
- Voltaic emits on a `System.Diagnostics.Metrics.Meter` and an `ActivitySource`, both named `Voltaic` (`VoltaicTelemetryNames.MeterName`, `ActivitySourceName`). A host subscribes with the OpenTelemetry SDK (`AddMeter("Voltaic")`, `AddSource("Voltaic")`) or Radiant (`settings.Sources.AddMeter`, `AddActivitySource`). Nothing is recorded until a collector subscribes, and a failing listener never affects a request.
- New public types: `VoltaicTelemetry` (`Enabled`, `PropagateTraceContext`, `Version`) and `VoltaicTelemetryNames` (every meter, instrument, span, and attribute name).
- Metrics:
  - Every inbound request and outbound call, on every protocol and transport: `voltaic.rpc.server.duration`, `voltaic.rpc.client.duration`, in-flight counts, and rejected messages, labeled by protocol, transport, method, outcome, and `error.type`.
  - Client connects (including the MCP handshake), connection losses, HTTP session recoveries, and stdio process starts.
  - The HTTP layer of `McpHttpServer` and `A2AHttpServer` by route template and status, and access-gate denials by reason.
  - Connections and sessions opened, closed (by reason), refused, and their lifetime; `voltaic.server.sessions.limit` reports `MaxSessions`.
  - MCP tool calls by tool and outcome, per stage (`validate_input`, `execute`, `validate_output`), schema validations, rate-limit decisions, notifications, pings, SSE streams and replays, `subscriptions/listen` streams, and notification queue depth and drops.
  - A2A agent runs, task transitions, and the push notification pipeline (`queued` and `deliver` stages, attempts, outcomes, pending, last success, webhook URL refusals).
  - `voltaic.build.info` with the version and runtime.
- Spans: a `Server` span per inbound request (`tools/call {tool}` and `prompts/get {prompt}` once known), a `Client` span per outbound call and connect, `stage:*` spans for tool calls, `{METHOD} {route}` for the HTTP layer, `a2a {method}`, `a2a.agent execute`, `a2a.push deliver`, and `a2a.push POST`. Status is set explicitly; failures add an `exception` event with the type and stack trace, never the message.
- W3C trace context crosses every boundary: HTTP clients send `traceparent`, MCP stream clients put it in `params._meta`, servers continue it, and push deliveries and background agent runs keep the trace. Plain `JsonRpcClient` calls never alter parameters.
- `A2AGrpcServer` sets Watson's telemetry settings on explicitly; its per-method spans nest under Watson's server span.
- Labels are bounded: unknown methods and tools are `_OTHER`, routes are templates, and no IDs, paths, payloads, or credentials reach metric labels.

### Fixes
- `subscriptions/listen` no longer misses a change made right after its acknowledgment: the subscription is active before the acknowledgment is written, and its notifications wait until the acknowledgment is out, so it is still the first message.
- `pattern` matching no longer overflows the stack on deeply nested lookarounds (up to the 500 levels the parser accepts) on platforms with small thread-pool stacks, such as macOS: when the stack runs low, the nested match continues on a dedicated thread.

### Tests
- New `Telemetry` suite (15 cases): each instrumented area, failure paths, trace propagation over TCP, HTTP, and gRPC, and the no-listener, disabled, and throwing-listener paths.
- Test portability on macOS: raw-socket requests to a `localhost` listener retry the other loopback family when refused, and the stdio test server's `--close-stdout` mode also closes the .NET host's duplicate of stdout.

### Documentation
- New `UPGRADING.md` holds the per-version upgrade tables (v1.x to v2.1.13) that were in the README. The README keeps a short "Upgrading" summary and one upgrade note in place of four per-release callouts.
- README: the version line names v2.1.13, and the test counts read 838 cases.

## v2.1.13
Resolves every finding of a four-part review of v2.1.12 against the MCP specification, then every finding of a second four-part review of this release before it shipped. Adds `subscriptions/listen`, message and session limits on every transport, and a per-revision conformance matrix.

### Subscribe and notify (2026-07-28)
- Every server serves `subscriptions/listen` on every transport:
  - The acknowledgment comes first, holding only the notification types the server supports.
  - Only the requested list changes and resource updates follow, each tagged with the subscription ID.
  - A client cancellation or a transport close ends the subscription silently; a stopping server ends it with a completion result.
  - `server/discover` now advertises `listChanged` and `resources.subscribe`.
- `McpHttpClient.ListenAsync(McpSubscriptionFilter, token)` opens a subscription and raises its notifications through `NotificationReceived`.

### Limits
- Every transport bounds one received message with `MaxMessageSize`: 16 MiB on stdio, TCP and HTTP, 1 MB on WebSocket, on servers and clients. Before, stdio, TCP Content-Length framing, HTTP bodies and client reads were unbounded, and the WebSocket property was not enforced.
  - Servers:
    - skip an oversized newline-delimited message with `-32600`;
    - close a Content-Length framed connection;
    - answer an oversized HTTP body with 413, checking a declared `Content-Length` before reading, also before authentication;
    - close a WebSocket with 1009.
  - Clients end the connection or fail the call.
  - Newline reading is linear time. It used to rescan the buffer.
- `McpHttpServer.MaxSessions` (10,000) and `MaxSessionsPerClient` (100) cap sessions:
  - An `initialize` beyond `MaxSessions` gets 503.
  - A client over its cap loses its least recently active session.
  - `ClientIdentifier` names clients behind a reverse proxy.
  - Stream logs of ended sessions are dropped, and the unbounded list of terminated session IDs is gone.
- All the `pattern` matches of one value share one step budget, sized by the whole value. A value split into many strings used to get a fresh budget per string: 142 strings cost 31 seconds, now 3.
- Resetting captures at each start position now counts as steps.
- Numbers:
  - Significant digits are kept as text, so parsing and comparing are linear in the digits. A number with 200,000 trailing zeros used to take seconds.
  - `multipleOf` with a divisor of up to 18 digits uses 128-bit arithmetic.
  - A written exponent may have at most 1,000 digits: a larger one fails validation, and a schema bound with one, or a `multipleOf` over 1,000 digits, is rejected at registration.
- Received messages may nest up to 256 levels, as schema validation does. Valid JSON nested more than 64 levels used to be answered as a parse error.

### Cancellation and batches
- A cancellation for an ID the receiver does not know is ignored, as the specification asks. Earlier releases remembered it for 30 seconds and silently dropped a later request with that ID. Servers and clients both changed.
- A cancellation read while a batch is still being answered drops the responses of the elements it names that had not finished. Refused elements count as unfinished until the batch response is assembled; an element whose handler finished is answered, as the specification allows.
- A refused batch no longer leaves its element IDs reserved for the life of the connection.
- Clients answer an empty batch with one `-32600` and each invalid element with `-32600`, as JSON-RPC 2.0 requires.

### Transports
- stdio and newline-delimited TCP split messages only at LF. A bare CR inside a message used to split it.
- A binary WebSocket message closes the connection with 1003. It used to be dropped silently.
- `InitializeResult` is cleared when a client connects and when a handshake starts.

### HTTP
- Error ids:
  - An id that is not a string or an integer is never echoed.
  - An unreadable id is `null` before 2025-11-25 and omitted from 2025-11-25 on, on every transport. The revision is the `MCP-Protocol-Version` header, else the session's, else 2025-03-26.
- Rate limits apply per client (principal and remote address across all sessions and WebSocket connections; the address on TCP), not per session.
- Queued server notifications no longer count as session activity, so an abandoned session expires.
- When the limit is reached, POST response streams are evicted before GET streams, so a long-lived GET stream stays resumable.
- A 405 carries `Allow`. An insufficient-scope challenge strips backslashes as well as quotes.
- `McpHttpClient`:
  - starts a new session after a 404 on `notifications/cancelled` without resending it;
  - sends `DELETE` for a session whose handshake then failed.

### 2026-07-28
- `inputResponses` (on `tools/call`):
  - A value recognizable as an elicitation, roots, or sampling result must match that result's schema, else `-32602`.
  - Any other value is ignored as unrecognized information, and the handler sees only the recognized responses.
  - Handshake-era calls ignore `inputResponses`.
- A handler's `resultType` must be `complete`, `input_required` (which must carry `inputRequests` or `requestState`), or `task` with the tasks extension advertised; anything else is `-32603`. Only `tools/call`, `resources/read` and `prompts/get` may return an input-required result.
- Application errors get their required data: `data.requiredCapabilities` for `-32021`, `data.supported` and `data.requested` for `-32022`. `-32042` and the reserved `-32000` to `-32019` become `-32603`.
- `Mcp-Param-*` numbers compare exactly: `4.2e1` matches 42; `42.00000000000000000000000000001` does not.
- A parameter of the wrong type gets a `-32602` message naming the JSON path instead of .NET internals.

### Schemas and features
- `pattern`:
  - Supports the ES2025 additions: pattern modifiers `(?ims-ims:...)` and the same group name in different alternatives.
  - The `i` modifier matches by Unicode simple case folding, from a generated Unicode 16.0 table.
  - Where V8 differs from ECMA-262, Voltaic follows ECMA-262: V8 does not fold `ſ`, `K`, `ẞ` or `Å` under `(?i:...)`, and it accepts some duplicate names that ES2025 forbids.
  - The step budget adds 4 steps per character squared, capped at 200,000,000, so ordinary quadratic matches such as `[a-z]+\d` on 5,000 characters fit.
  - Loop scans and backreference comparisons count as steps.
  - Exactly 500 nested groups are accepted.
- A tool argument string or property name with an unpaired UTF-16 surrogate fails validation wherever it appears. Any other parameter string that is not valid Unicode is `-32602`, including in `prompts/get`.
- URI templates:
  - `:n` prefixes count decoded characters, in query expressions too.
  - A variable with both a prefix and `*` is rejected.

### Documentation
- COMPATIBILITY.md:
  - A "Verified by" column names the test suites behind each requirement.
  - New rows cover subscribe and notify, and the limits.
  - The cancellation, rate-limit, batch, error-id, budget and number rows are corrected.
  - `subscriptions/listen` is no longer listed as not implemented.
- README:
  - New: subscriptions, the limits, and the error-id policy.
  - Corrected: the cancellation, rate-limit client, session activity, 404 recovery, URI template, `inputResponses`, budget and number descriptions, and the server-request text (`2026-07-28` servers send no requests).

### Tests
- New suites:
  - `Mcp.RevisionMatrix` (20): the same core scenario for each of the five revisions on stdio, TCP, WebSocket and Streamable HTTP. It uses raw channels and a shared fixture; Test.McpServer has a `--matrix` mode.
  - `Mcp.Settle` (16), `Mcp.Limits` (7), `Mcp.Closeout` (17) and `Mcp.RegexModern` (8).
- Rewritten and superseded cases:
  - `CancelBeforeRequestIsIgnored`, `LastActivityUnchangedOnEnqueue`, `WebSocketKeepsUtf8SplitAcrossReads`, `DiscoverAdvertisesChangeNotifications` and `TaskResultNotOverwritten` are rewritten.
  - A numeric-header case is added.
  - Three `Mcp.Polish` cases are superseded.

## v2.1.12
Resolves every finding of a four-part review of v2.1.11 against the MCP specification.

### Cancellation and clients
- A request rejected before it runs (for example for a bad `_meta`, or before `initialize`) gets no response once its cancellation has arrived. The same holds for server requests a client would reject.
- When a connection drops, calls waiting for a response fail at once with `IOException`. A cancellation for a timed-out call goes only to the connection the call was sent on, never to a later one.
- The stdio client shuts down (closes input, then SIGTERM, then kill) a server process that already closed its stdout.
- A failed explicit `InitializeAsync` closes the connection and throws `InvalidOperationException`, as the documentation says.
- `McpHttpClient` requests its configured protocol version on every handshake. It used to request the one negotiated earlier, or `2026-07-28` after a stateless connection.

### HTTP
- A session stays alive after a long request ends: activity is recorded when a request finishes as well as when it starts. An open GET stream keeps its session alive at any timeout, because heartbeats come every third of `SessionTimeoutSeconds`, at most 30 seconds.
- Each session is its own rate-limit client, and the log message limit follows the client (it was per request for HTTP requests without a session). Changing `RateLimits.LogMessagesPerSecond` takes effect at once.
- A rejected notification's error response carries no `id`.
- A 404 on `notifications/initialized` no longer starts a session recovery that could deadlock the handshake.
- A session is checked again just before it expires, so a request that arrives meanwhile keeps it.

### Schemas and features
- `pattern`:
  - The step budget is 10,000,000 steps plus 200 per input character, so linear and quadratic work on long inputs fits.
  - An exhausted match fails the whole validation, even inside `not`, `oneOf`, or `if`. It used to pass there.
  - A pattern starting with `^` is tried only at the start of the input.
  - A complete `{n}` with nothing to repeat is an error.
  - Group names follow ECMA-262 identifier rules, including `\u` escapes.
  - A backreference never splits a surrogate pair.
  - Groups nested more than 500 deep are rejected instead of overflowing the stack.
- A string argument with an unpaired UTF-16 surrogate is an input validation error (`isError`), not `-32603`.
- A `$ref` pointer into an embedded resource resolves in that resource and its dialect.
- `uniqueItems` compares numbers exactly, and numbers with huge exponents compare exactly.
- `multipleOf: 1e-400` and `maxLength: 1e400` are accepted.
- Malformed schemas are rejected at registration: `type: []`, an invalid `$anchor`, and a JSON pointer array index with a leading zero. draft-07 checks no `$defs` beside `$ref`.
- `completion/complete` requires `argument.value`.
- URI templates honor `:n` prefixes and empty values.

### Documentation
- COMPATIBILITY.md and README:
  - The late-status disclosure names the log-message case.
  - The general categories follow the runtime's Unicode version (15.0 on .NET 8, 16.0 on .NET 10).
  - The evaluation budgets are disclosed.
  - Unpaired surrogates and the 500-level nesting limit are listed as stricter than required.
  - The description requirement applies to every revision.
  - Priming applies from 2025-11-25.
  - Completion rate limiting is a SHOULD.
  - URI template matching is described.
- The `NotifyCancelled` documentation and the `SseRetryIntervalMs` XML doc are corrected.

### Tests
- New suite `Mcp.Polish` (12) and three more `Mcp.RegexEngine` cases.

## v2.1.11
Resolves every finding of a four-part review of v2.1.10 against the MCP specification.

### Schemas
- **`pattern` runs on Voltaic's own ECMA-262 engine.** It no longer translates to .NET regular expressions, which work on UTF-16 units rather than code points. The engine follows the syntax and semantics of the `u` flag that JSON Schema recommends:
  - Matching works on code points: an emoji or a supplementary-plane letter is one character to `.`, negated classes, `\S`, `\p{L}`, quantifiers, and classes.
  - `\p{...}` takes general categories by short or long name (`LC` and `Cased_Letter` are cased letters only), plus `Any`, `ASCII`, and `Assigned`.
  - Backreferences follow ECMA-262: a forward reference matches empty, and captures are reset on every repetition. Lookbehind matches right to left.
  - Named groups may contain `$`.
  - Escaped backslashes and hyphens keep their meaning in classes (`[\\-\w]`, `[\--0]`).
  - It is an iterative backtracking machine, so a long input cannot overflow the stack. A step budget stops catastrophic backtracking, and the value then fails validation.
  - Three unambiguous Annex B forms are also accepted: identity escapes such as `\_`, a literal `{`, `}`, or `]`, and `[\w-.]`.
  - Other syntax that is not ECMA-262, and script or binary Unicode properties, are rejected at registration.
- An embedded resource (`$id`) is validated in the dialect its own `$schema` declares, and an unsupported embedded dialect is rejected at registration.
- A relative root `$id` resolves against the document.
- Numbers are compared exactly, whatever their precision or range (`minimum`, `maximum`, the exclusive bounds, `multipleOf`, and `enum`/`const` equality). `0.3` is a multiple of `0.1`.
- **Rate limits** (new `RateLimits` on every server), per client. A client is a session, or the principal and remote address of an HTTP request without one:
  - Tool calls: 100 per second. A call over the limit gets an `isError` result.
  - Completions: 100 per second. A request over the limit gets no suggestions.
  - Log messages: 200 per second. Messages over the limit are not sent.

### Clients
- Each connection requests the configured protocol version. Clients used to request the version negotiated with the previous server.
- Code that runs after an awaited call no longer runs on the client's receive loop. Blocking there used to stop the client from reading responses and answering pings.
- `Disconnect` followed at once by `ConnectAsync` works. The old receive loop could mark the new connection as disconnected.
- The last progress update always arrives. An update held back by the rate limit is sent by the server just before the response, and the client delivers the last one it held back before completing the call.

### Stream transports and 2026-07-28
- A `notifications/cancelled` whose `_meta` carries `clientInfo` is honored again. v2.1.10 dropped it. The missing-version `-32602` rule now applies to requests only, and a batch element with a malformed `_meta` gets that `-32602` rather than a stateless refusal.

### HTTP
- A session with a request still running is never expired, however long the request takes. Sessions are checked every half timeout, between 5 and 60 seconds.
- With `SseReplayBufferSize = 0`, POST response streams keep their event IDs and priming event; only replay is off.

### Documentation
- COMPATIBILITY.md:
  - The late insufficient-scope 403 is disclosed for 2025-03-26 and 2025-06-18 too.
  - The section 3 introduction no longer calls every trade-off configurable.
  - The pattern rows describe the new engine.
  - The rate-limit row is new.
  - The stateless `-32602` rule is scoped to the stream transports.
- README: the metadata path, health check, session expiry, progress wording, `initialize` without a version (`-32602`), and server requests on HTTP streams are corrected.
- XML docs: `AuthenticationHandler`, `SessionTimeoutSeconds`, and `SseReplayBufferSize` are corrected.

### Tests
- New suites `Mcp.RegexEngine` (6), `McpClients.Hardening` (5), and `McpServers.Hardening` (5).

## v2.1.10
Resolves every finding of a four-part review of v2.1.9 against the MCP specification.

### Security-relevant
- **A request method sent without an `id` is never run.** A message such as `{"method":"tools/call",...}` without an `id` was run as a notification. That skipped every check a request gets: the 2026-07-28 header and `_meta` rules on HTTP, `initialize`-first on stream transports, and `clientCapabilities`. A notification is now only a `notifications/*` method. Anything else without an `id` is dropped on stream transports and gets 400 on HTTP.

### Lifecycle and cancellation
- **A cancellation that follows its request always applies.** Requests start on the thread pool while cancellations are handled in order, so a cancellation that arrived right after its request could miss it (about 1 in 10 in tests). A cancellation for a legitimately reused 2026-07-28 ID was also ignored. Request IDs are now reserved in message order before the request starts, on servers and in every client.
- The stdio server stops when the client leaves a ping unanswered, even while a read from stdin is pending. `RunAsync` no longer blocks until the client writes or closes stdin.
- Progress is rate-limited, and clients track progress tokens:
  - Servers send at most one progress update per `ProgressIntervalMs` (new, default 20 ms) per request, and always send the final one.
  - Clients deliver `notifications/progress` only for the progress tokens of their requests in flight, at the same bound (`ProgressIntervalMs` on every client).
- New `InitializeTimeoutMs` (default 30000) and `InitializeAsync(int timeoutMs, ...)` on `McpClient`, `McpTcpClient`, and `McpWebsocketsClient`.
- Notifications wait for a successful `initialize` response. A refused duplicate `initialize` no longer releases them.

### 2026-07-28
- Caching hints are added to the serialized response, by method: every complete result of `server/discover`, `tools/list`, `prompts/list`, `resources/list`, `resources/templates/list`, and `resources/read` carries `ttlMs` and `cacheScope`. That includes results from `RegisterMethod`, and result objects shared between concurrent requests. The old approach stamped the shared result object and then reverted it, which raced: about 1 in 5 concurrent responses lost the hints.
- An elicitation mode other than `form` or `url` is `-32603`, not `-32021` with a made-up capability.
- On stdio, TCP, and WebSocket, a request whose `_meta` has the stateless client fields but no string protocol version gets `-32602`. It was served as handshake-era.
- `McpHttpClient.CallToolStatelessAsync` without a callback answers input requests with the handlers registered through `RegisterRequestHandler`, whose capabilities the client declares.
- `McpHttpClient` applies only the specification's `x-mcp-header` rules to other servers' tools. A parameter typed by its `enum` or `const` values is accepted everywhere, and an integer with wide schema bounds is accepted from other servers.
- `ResponseKeepAliveMs` defaults to 15000. A stateless handler that runs silently for longer gets keep-alives, so a client that disconnects cancels it, as the revision requires.

### HTTP
- A notification or response the server cannot accept (for example with the wrong `jsonrpc` member) gets 400, including in a batch that holds nothing else. It used to get 200 with a `-32600` body.
- An MCP endpoint can be mounted at `/`. The health check yields to it, and the listener prefix is valid.
- `ProtectedResourceMetadata.Resource` must be an absolute http(s) URL without a fragment. Anything else would have produced a metadata URL that is never served.
- `McpHttpClient` resumes an interrupted POST response stream on a server without sessions.
- The `SseReplayBufferSize` and `SseRetryIntervalMs` documentation describes POST streams, priming by revision, and `MaxResumableStreamsPerSession`.

### Schemas and features
- `pattern` translation:
  - A class next to a negated shorthand keeps its meaning. `[\S^]` no longer matches a space.
  - `\u{...}` works, and the ECMA-262 general category names (`\p{Letter}`, `\p{gc=Lu}`) work.
  - A hyphen next to a class shorthand is literal (`[\w-.]`).
  - Syntax ECMA-262 does not define that .NET would read its own way (`\A`, `\Z`, `\z`, `\G`, `\a`, `\e`, inline options, comments, atomic and conditional groups) is rejected at registration. So are script properties.
- `required`, `dependentRequired`, and draft-07 `dependencies` enforce the empty property name `""`.
- draft-07:
  - References in the sibling containers of a `$ref` are checked at registration.
  - The siblings' own keywords are not checked (draft-07 ignores them).
  - `"items": []` is allowed.
  - Each dialect checks only its own definitions keyword.
- A tool name ending in a newline is rejected.
- Output of a tool with a typeless object-only output schema must be an object only on 2025-06-18 and 2025-11-25, the revisions that receive the schema.
- Resource templates extract `{&var}` variables that follow a `{?var}` expression.

### Documentation
- COMPATIBILITY.md:
  - The Streamable HTTP row is not applicable to 2026-07-28.
  - The authorization row notes that token validation is the application's.
  - The progress and cancellation rows describe the new behavior.
  - The relaxations list the `id: null` error responses and the new strictness.
  - The keep-alive trade-off is described as such.
- README: a 2026-07-28 result never carries `resultType: "task"` (tasks are not implemented). The `McpToolCallContext` example checks `requestState`. Authentication failures never reach a handler.

### Tests
- New suites `Mcp.SchemaClosure` (6), `McpStreams.Closure` (10), and `McpHttp.Closure` (4). Each behavior case fails against v2.1.9.

## v2.1.9
Resolves every finding of a four-part review of v2.1.8 against the MCP specification, and corrects COMPATIBILITY.md where it overstated or misstated v2.1.8.

### Security-relevant
- **Protected resource metadata is served only at the URL derived from its resource identifier** (RFC 9728 section 3.3). For `https://host/mcp` that is `/.well-known/oauth-protected-resource/mcp`; the root form is served only for a resource without a path. Before, the root and `/mcp` forms were always served, and a client that checks the `resource` value against the URL it fetched could reject them. Every Bearer challenge that lacks `resource_metadata` names the served URL; an `AuthenticationHandler` that passed the root URL to `BearerChallenge` (as the README example did) should pass null instead. The README example and the `ProtectedResourceMetadata` documentation are corrected.
- The README's Multi Round-Trip example now checks that `requestState` names the same path before acting on the confirmation, and explains that `requestState` and `inputResponses` come from the client and need integrity protection when a handler relies on them.

### Schemas
- **`pattern` follows ECMA-262 fully.** `$` matches only at the end of the string (not before a final newline), `.` excludes `\r`, ` `, and ` `, `\s` is the ECMA-262 white space set (including ` ` and `﻿`), also inside character classes and their negations, and `[]` and `[^]` behave as in ECMA-262.
- **Schemas with malformed keyword values are rejected at registration**: an unknown `type` name or a repeated one, a non-numeric `minimum`/`maximum`/`exclusiveMinimum`/`exclusiveMaximum`, a `multipleOf` that is not positive, a negative or fractional count, a `pattern` (or `patternProperties` key) that is not a regular expression, a subschema that is not an object or boolean, and so on. They were ignored keyword by keyword. Unknown keywords are still ignored, as are keywords of the other dialect.
- **Only applicator keywords hold subschemas.** A property named `enum`, `const`, `default`, or `examples` is now indexed as a schema (its references are checked and its anchors resolve), and `$ref` or `$id` inside an unknown keyword is no longer treated as part of the schema. In draft-07, `$ref` hides every sibling, including `$id`.
- Before 2026-07-28, boolean property subschemas are sent as `{}` and `{"not": {}}`, since those revisions' tool schemas map properties to objects.
- On handshake sessions, a tool whose typeless output schema is advertised as an object schema must return an object; anything else is `-32603`.

### Lifecycle
- **Server notifications never precede the `initialize` response.** A `list_changed` raised while a connection was initializing could be written before the response.
- A cancellation for a request the server rejected as malformed (with a readable ID) or refused in a batch is ignored, and a cancellation that arrived before such a rejection is discarded with it, so neither can cancel a later request reusing the ID. Clients now track the server requests they answered the same way.
- A server whose ping times out sends `notifications/cancelled` for it.
- Clients answer a request with a `null` ID with `-32600` (ID `null`), answer a `RegisterRequestHandler` result that is not a JSON object with `-32603`, and refuse a batch from the server with one `-32600` on 2025-06-18 and later.
- An `initialize` refused because its ID was in use no longer prevents a later `initialize`.
- The stdio server ends messages with `\n` on every platform (it wrote `\r\n` on Windows).

### HTTP
- The Voltaic-specific `/events` stream ends when its session is deleted or expires; before, it kept the connection open and spun.
- A request naming 2026-07-28 inside an HTTP batch gets `-32600`, as on the stream transports.
- Stateless routing signals are read with `JsonDocument`, so a params member of an unexpected type (for example `"uri": 5` on `tools/call`) no longer hides the protocol version and name.
- New `MaxResumableStreamsPerSession` (default 8) sets how many streams each session keeps for `Last-Event-ID` resumption.
- `McpHttpClient` in stateless mode: `CallAsync<T>` sends stateless requests (it sent sessionless handshake requests), each call's `timeoutMs` is honored, a response body that breaks off is re-issued once with a new ID, and `Disconnect` leaves stateless mode, so a later `ConnectAsync` or `ConnectStreamableAsync` performs a handshake.

### Documentation
- COMPATIBILITY.md: `-32021` is not applicable to 2025-11-25 (insufficient scope is 403 there), 2025-03-26 authorization is marked as conforming (the authorization server is the application's, as in later revisions), the batching row covers HTTP, the handling of a missing `resultType` is listed as specified behavior rather than a relaxation, and the session-plus-stateless-header behavior and the resumable stream limit are disclosed.
- README: conformance and upgrade notes for all of the above; `StructuredContent` documents null versus JSON `null`.

### Tests
- New suites `Mcp.SchemaRigor` (4), `McpStreams.Rigor` (7), and `McpHttp.Rigor` (8), plus `Mcp.SchemaKeywords.MalformedKeywordsAreRejectedAtRegistration` and `McpStreams.Conformance.ClientsRefuseBatchesWithoutBatching`. Each new behavior case fails against v2.1.8 (722 in total).

## v2.1.8
Resolves every finding of a four-part review of v2.1.7 against the MCP specification, and corrects COMPATIBILITY.md, which overstated v2.1.7.

### Security-relevant
- **`Mcp-Name` for `resources/read` is checked against `params.uri`.** It was checked against `params.name` when present, so a stateless request could pass header validation with one value while the server read another URI. `tools/call` and `prompts/get` use `params.name`; other methods have no `Mcp-Name` source.

### Transports and lifecycle
- **The stdio client uses UTF-8.** `McpClient` did not set the child process's stream encodings, so on Windows they followed the console code page (for example 437) and non-ASCII text from servers built on other SDKs was garbled. Standard input, output, and error are now UTF-8 without a byte order mark, and lines end with `\n`.
- A cancellation for a request the server rejected before running it (for example for a bad `_meta`) is ignored like one for an answered request, so a reused ID is never cancelled by it; up to 4096 recent IDs are remembered.
- An unanswered ping is a connection failure, as the ping utility asks: servers close the connection, and clients disconnect, after `PingFailureThreshold` consecutive failures (default 1; 0 only logs). A ping answered with an error counts as unanswered. New `PingFailureThreshold` on every client and on the stdio, TCP, and WebSocket servers.
- Cancellation reasons are logged by servers and clients.
- A batch element that names 2026-07-28 in its `_meta` gets `-32600`; that revision allows one message at a time.

### Schemas and results
- **Schemas are validated in their declared dialect with that dialect's keywords only.** 2020-12 no longer applies draft-07 `dependencies`, and rejects the array form of `items` at registration; draft-07 no longer applies `prefixItems`, `dependentRequired`, `dependentSchemas`, `minContains`, `maxContains`, `unevaluated*`, `$anchor`, or `$dynamicRef`, and a draft-07 `$ref` overrides its sibling keywords. The boolean `exclusiveMinimum`/`exclusiveMaximum` of draft-04 is not applied.
- **References resolve within their resource:** a subschema with its own `$id` is a resource whose pointers and anchors are its own; a draft-07 `$id` of the form `#name` is an anchor; `$dynamicRef` follows the dynamic scope.
- `pattern` uses ECMA-262 semantics (`\d` and `\w` are ASCII).
- A typeless output schema is kept as written. Sessions before 2026-07-28 receive it with `"type": "object"` when it only describes objects, and without it otherwise.
- `McpToolCallResult.FromStructured(null)` sends JSON `null` as `structuredContent` (2026-07-28 allows any value); older sessions receive the text block.
- `MissingRequiredClientCapability` always carries `data.requiredCapabilities`.

### HTTP
- A notification the server cannot accept gets 400 (also in a batch of notifications) instead of 202.
- A 2025-03-26 batch in which a request fails for a missing scope is answered 403 with the `insufficient_scope` challenge; the body still carries every response.
- A stateless POST whose body is not JSON gets 400 `-32700`.
- In stateless mode, `McpHttpClient.CallAsync` and `NotifyAsync` send `MCP-Protocol-Version` and `_meta` like the other stateless calls, and a non-string `resultType` is rejected.

### Documentation
- COMPATIBILITY.md lists client and server transports separately (the stdio, TCP, and WebSocket clients speak the handshake revisions only), marks 2025-03-26 authorization as the application's, and lists the late-status and silent-handler behaviors as disclosed.
- README corrections: a 2026-07-28 `ping` gets `-32601`; a sessionless request other than `initialize` gets 400; `?session=` works on `/events` only; only tools can be unregistered.

### Tests
- New suites `Mcp.SchemaDialectsExact` (6), `McpStreams.Strict` (6), and `McpHttp.Strict` (5). `Test.McpServer` gained a `--raw-utf8` mode that writes unescaped UTF-8, and the stdio test forces code page 437 so it fails without the fix (701 in total).

## v2.1.7
Closes every remaining MUST, MUST NOT, SHOULD, and SHOULD NOT gap found by the v2.1.6 review; see [COMPATIBILITY.md](COMPATIBILITY.md) for the per-revision matrix, now all conforming or not applicable.

### Schemas
- Tool schemas are validated in their declared dialect: JSON Schema 2020-12 (the default) or draft-07. `unevaluatedProperties`, `unevaluatedItems`, `$anchor`, `$id`, `$dynamicRef`/`$dynamicAnchor`, and draft-07 `dependencies` are enforced. `RegisterTool` rejects another dialect, and any `$ref` that cannot be resolved within the schema, instead of validating permissively.
- An output schema of any type is accepted; `tools/list` omits a non-object one for sessions before 2026-07-28, whose schema requires an object.

### Lifecycle, JSON-RPC, and cancellation
- A cancellation that arrives after the response is ignored, so it can never cancel a later request that reuses the ID (2026-07-28 allows reuse).
- On a connection that completed a handshake, a 2026-07-28 request's notifications follow its own revision.
- Request IDs must be strings or integers; a notification method sent with an `id` is `-32601`; two concurrent `initialize` requests produce one success; a result that is not a JSON object is `-32603` on every revision.
- `BroadcastNotificationAsync` on `McpTcpServer` and `McpWebsocketsServer` reaches initialized sessions only, skipping revisions that do not define the notification.
- Registering or removing tools, resources, templates, and prompts sends `list_changed` automatically.
- Clients (`McpClient`, `McpTcpClient`, `McpWebsocketsClient`, `McpHttpClient`) and the stdio, TCP, and WebSocket servers ping the other side every `PingIntervalMs` (default 30000) after `initialize`; `PingTimeoutMs` sets the wait.
- `McpClient.Shutdown` closes the server's input, waits `ShutdownGracePeriodMs`, sends SIGTERM on Linux and macOS and waits `TerminateGracePeriodMs`, then kills the process.
- Stream clients declare `elicitation` only for revisions that define it. `McpTcpClient.Disconnect` closes its socket.

### 2026-07-28
- Input requests with `includeContext` require `sampling.context`; an unknown elicitation mode requires that mode's capability.
- A stateless HTTP client that closed its stream cancels the request at the next write. `ResponseKeepAliveMs` now defaults to 0, so responses keep their exact status (400 for a late `-32021`, 403 for insufficient scope) unless the client asked for notifications.
- A stateless POST body must be a single request or notification: batches and client responses get 400 `-32600`.
- `McpHttpClient` retries any stateless request after `-32022` with a version the server lists (when `autoNegotiate` is on).
- `McpInsufficientScopeException.ErrorCode` is 403, outside the JSON-RPC reserved range (it was -32003, in the range 2026-07-28 reserves).

### HTTP
- `McpHttpClient` starts a new session after a 404 on every path: requests, notifications, its GET stream, resumed response streams, and answers to server requests.
- `MCP-Protocol-Version` must name a version the server negotiates (the handshake cap applies) and, on a session, the session's negotiated version; otherwise 400.
- The `resource_metadata` URL in challenges is derived from `ProtectedResourceMetadata.Resource`, so it is correct behind a TLS-terminating proxy, and the metadata is served at that resource's path.
- Sessionless `/rpc` requests follow the lifecycle (`initialize` first); `EnableLegacyEndpoints = false` turns `/rpc` and `/events` off.
- A terminated or expired session's GET stream ends at once, so its client learns to start a new session. `GET /mcp` sends a priming event only from 2025-11-25. Stopping the server no longer logs a spurious error.

### Tests
- New suites `Mcp.SchemaDialects` (4), `McpStreams.Compliance` (9), and `McpHttp.Compliance` (11); tests of sessionless `/rpc` calls, non-object results, and output schemas were updated (684 in total).

## v2.1.6
Fixes the deviations a second specification review of v2.1.5 found. Verified with the MCP Inspector CLI, the official Python MCP SDK (both directions), Claude Code 2.1.281, and the official A2A Python SDK.

### Transports and lifecycle
- **WebSocket UTF-8.** `McpWebsocketsServer` and `McpWebsocketsClient` decoded each read separately, so a multi-byte character split between reads was corrupted for peers that send raw UTF-8 (such as the Python SDK). Messages are now decoded across reads.
- **Cancellation.** A `notifications/cancelled` that arrives before its request (requests start concurrently) now suppresses it. After cancellation, and after the response, a handler's `ReportProgressAsync` and `LogAsync` send nothing, as the specification requires.
- **Clients honor cancellation of server requests.** When a server cancels a request it sent (for example `sampling/createMessage`), the client cancels the handler's token and sends no response.
- **Server-level progress.** `NotifyProgressAsync` on the TCP, WebSocket, and stdio servers uses the calling handler's request, and otherwise sends only when exactly one active request carries the token, since two clients may use the same one.
- A handler that returns null answers `{}` (a result response must carry `result`). Params members of the wrong JSON type are `-32602` instead of `-32603`, and `completion/complete` with a null `ref` no longer fails internally.
- The stream clients' `ProtocolVersion` accepts only versions `initialize` can negotiate.

### Features
- `structuredContent` that is not an object is removed for `2025-06-18` and `2025-11-25` sessions, whose schemas require an object; the text block keeps the data.
- Resource templates: reserved (`{+var}`) and fragment values may contain commas, exploded variables (`{/var*}`) match several segments, and variable names may contain dots and percent-encoded characters, as RFC 6570 allows.
- Input requests (2026-07-28) check nested capabilities: URL-mode elicitation needs `elicitation.url`, form mode needs `elicitation.form` when the client lists modes, and sampling with tools needs `sampling.tools`; `-32021` names the missing path. `McpToolCallContext.ClientSupports` accepts dotted paths.
- `server/discover` without the `_meta` protocol version is `-32602`.

### HTTP
- The `-32022` supported list names only versions the server accepts (`MaximumHandshakeProtocolVersion` applies), as on the other transports.
- `Mcp-Param-*` headers are validated whatever the argument's JSON type; objects and arrays cannot be mirrored and are rejected. `McpHttpClient` mirrors values of another type as that type.
- Every Bearer challenge on a 401 or 403 names `resource_metadata` when `ProtectedResourceMetadata` is set, including challenges built by the `AuthenticationHandler`.
- POST response streams on a session are resumable: events carry IDs, a priming event starts the stream from `2025-11-25`, and `GET` with `Last-Event-ID` replays the missed events and ends after the response.
- `AdvertiseTasksExtension` documents that the application must register the `tasks/*` methods itself.
- README "Specification conformance" explains why an error raised after a response stream has started arrives in the stream rather than as a 400 or 403.

### Tests
- New suites `McpStreams.EdgeCases` (12) and `McpHttp.EdgeCases` (4); `Mcp.HeaderParameters.WrongTypeArgumentIsToolError` mirrors the value as a conforming client must.

## v2.1.5
Brings Voltaic to full conformance with the MUST and SHOULD requirements of the five MCP revisions, on every transport. A review against v2.1.4 found lifecycle, JSON-RPC, notification, cancellation, and HTTP requirements that were not enforced or not implemented; all are fixed here. The only remaining differences are optional features and a short list of deliberate leniencies (README "Specification conformance"). stdio, TCP, and WebSocket servers now share one message processor with per-connection session state, so every rule below applies to all of them alike.

### Lifecycle and JSON-RPC (all transports)
- **`initialize` comes first and only once.** Requests other than `ping` (and `server/discover`) before `initialize` get `-32600`, as does a second `initialize`. `initialize` must carry `protocolVersion`, `capabilities`, and `clientInfo` (`-32602` otherwise); the result includes `instructions` when `ServerInstructions` is set.
- **Clients initialize on connect.** `McpClient`, `McpTcpClient`, and `McpWebsocketsClient` send `initialize` and `notifications/initialized` after connecting (new `AutoInitialize`, default true; `InitializeAsync`, `InitializeResult`, `ProtocolVersion`, `ClientName`, `ClientVersion`, `ClientCapabilities`). A failed handshake disconnects and `ConnectAsync`/`LaunchServerAsync` return false.
- **Envelope rules.** A `null` id, a missing or wrong `jsonrpc`, a non-string `method`, or a message that is not an object gets `-32600`; MCP `params` that are not an object get `-32602`.
- **Batches only on 2025-03-26.** Batches are answered with an array on `2025-03-26` sessions and rejected otherwise; an empty batch is `-32600`, and `initialize` may not be batched. Every client now accepts batches from the server.
- **Concurrent requests and cancellation.** Requests on one connection run concurrently (a `ping` is answered while a tool runs), writes are serialized, and `notifications/cancelled` cancels the handler's token and suppresses its response (`initialize` cannot be cancelled). Clients send `notifications/cancelled` when a call times out or its token is cancelled.
- **TCP framing.** `McpTcpServer` accepts newline-delimited JSON (the stdio framing) and Content-Length framing, detected per connection; a line that is not JSON closes the connection. `McpTcpClient` sends newline-delimited JSON by default (new `NewlineDelimited`; set false for Voltaic TCP servers before 2.1.5).
- **stdio keeps stdout clean.** `McpServer.RunAsync` redirects `Console.Out` to stderr while it runs, so a tool that writes to the console cannot corrupt the protocol stream.

### Notifications
- `list_changed` notifications go only to sessions that completed `initialize`; `notifications/resources/updated` only to sessions subscribed to that URI (subscriptions are per session and removed by `resources/unsubscribe`).
- `logging/setLevel` is applied per session, and log notifications below the level are not sent; an unknown level is `-32602`.
- Progress goes only to the client whose in-flight request carries the token, must increase (`ArgumentOutOfRangeException` otherwise), and stops when the request ends. New `McpToolCallContext.ProgressToken`, `ReportProgressAsync`, `LogAsync`, and `ClientSupports`.
- `McpServer` (stdio) gains `NotifyToolsChangedAsync`, `NotifyResourcesChangedAsync`, `NotifyPromptsChangedAsync`, `NotifyResourceUpdatedAsync`, `NotifyLogMessageAsync`, and `NotifyProgressAsync`, matching TCP and WebSocket. `NotifyCancelledAsync`/`NotifyCancelled` are obsolete no-ops: a server may only cancel requests it sent.
- Results and notifications are downgraded to the negotiated revision: fields a revision does not define are removed, and content types it lacks (audio before 2025-03-26, `resource_link` before 2025-06-18) become text.

### Features
- Tool names must be 1-128 characters of letters, digits, `_`, `-`, and `.` (`ArgumentException` at registration). Input and output schemas must be objects (`type: "object"` is added when missing; another type is rejected). A tool with an `outputSchema` must return `structuredContent` (`-32603`). `tools/call` arguments must be an object, and prompt arguments must be strings (`-32602`).
- Resource not found is `-32002` on handshake-era revisions (`-32602` on 2026-07-28), with the URI in `data`. Resource templates are matched with full RFC 6570 support (reserved, fragment, label, path, and query expressions).
- Completions return at most 100 values with `total` counting all of them, and references to unknown prompts or resources are `-32602`.
- `initialize` always advertises `tools`, `resources` (with `subscribe`), `prompts`, `completions`, and `logging`, which all work. Cursors are opaque and stay valid when the list changes between pages.
- Tool input schemas are validated with the full JSON Schema 2020-12 vocabulary.
- `McpAnnotations` gains `Audience`, `Priority`, and `LastModified`; `McpResourceLinkContent.Name` is required (never null) and gains `Title`, `Description`, `Size`, `Annotations`, `Icons`, and `Meta`.
- New `ServerInstructions` and `PageSize` on every MCP server (they were HTTP-only or not configurable). The servers' `ProtocolVersion` property is obsolete: `initialize` must name a version, so it had no effect.

### 2026-07-28
- `_meta` must carry the protocol version and `clientCapabilities` (400 `-32602`); an optional `io.modelcontextprotocol/logLevel` (`McpProtocol.MetaLogLevelKey`) turns on log notifications for that request. Every result carries `resultType` (a handler returning something that is not an object is `-32603`) and `serverInfo` in `_meta`. `ping`, `logging/setLevel`, `resources/subscribe`, and `resources/unsubscribe` are not served (404 `-32601`). A tool asking for input the client declared no capability for gets `-32021`.
- On HTTP, a POST response switches to SSE only when progress or log notifications are sent, and closing a stateless response stream cancels the request (keep-alives detect it; new `McpHttpServer.ResponseKeepAliveMs`, default 2000).
- `McpHttpClient` retries with a server-listed version after `-32022`, re-issues a request once with a new ID when its SSE stream ends without a response, rejects unknown `resultType` values, and merges caller `_meta` with its own.

### HTTP
- A 401 always carries `WWW-Authenticate` (`Bearer`, with `resource_metadata` when `ProtectedResourceMetadata` is set). New `AuthenticationResult.InsufficientScope` and `McpInsufficientScopeException` (code `-32003`) produce 403 with `error="insufficient_scope"` and the scope; `BearerChallenge` gains a `scope` parameter.
- `DELETE /mcp` requires the session's owner (404 otherwise). Endpoint paths match exactly, and a session ID in the query string is accepted only on `/events`. Unknown-session errors on GET and DELETE have JSON-RPC bodies.
- `McpHttpClient` initializes a new session and retries once after a 404, sends `DELETE` on `Disconnect`, sends `notifications/cancelled`, and sends `ClientCapabilities` in `initialize`.

### Tests
- New suites `McpStreams.Conformance`, `McpStreams.Notifications`, `McpStreams.Features`, `McpHttp.Conformance`, `McpHttp.ClientConformance`, and `Mcp.SchemaValidation`; existing tests were updated for the stricter lifecycle (644 in total). `Test.McpServer` gained a `chatty` tool that writes to the console.

## v2.1.4
Closes MCP specification deviations found by a full review of Voltaic against the five published revisions. Verified end to end with the MCP Inspector CLI 2.8.0, the official Python MCP SDK 2.2.0 (as a client of Voltaic over HTTP and stdio in automatic, legacy, and 2026-07-28 modes, and as a server for Voltaic's clients), Claude Code 2.1.281 (HTTP, authenticated HTTP, stdio), and the official A2A Python SDK 1.1.5.

### Clients answer server requests
- **Every client now answers requests the server sends it.** `McpClient`, `McpWebsocketsClient`, `McpTcpClient`, `JsonRpcClient`, and `McpHttpClient` treated a server request (a message with `method` and `id`) as a stray response and dropped it, so a server that pinged its clients (the specification requires the receiver to answer `ping` promptly) never got an answer. MCP clients now answer `ping` with `{}`; other methods are answered by handlers registered with the new `RegisterRequestHandler`/`UnregisterRequestHandler`, and anything else with `-32601`. A handler's `McpProtocolException` is sent as its error, and other exceptions as `-32603` without details. `McpHttpClient` POSTs each answer on the session, declares the `roots`, `sampling`, and `elicitation` capabilities in `initialize` when handlers for them are registered, and ignores stream requests in stateless 2026-07-28 mode, where they are forbidden. Writes are now serialized on every stream transport.

### Server fixes
- **Tool handler exceptions are tool execution errors.** A handler that throws now produces a result with `isError: true` instead of JSON-RPC `-32603`, as the specification prescribes for API and business-logic failures, so the model can react. Tool outputs must be sanitized, so the text is generic by default and the exception goes to `Log` (the `-32603` error used to carry the message in `data`). New `McpToolException` sends its message to the model as written, and new `IncludeToolExceptionMessages` (on every MCP server) shows every message. `McpProtocolException` still produces a protocol error, and cancellation still propagates. An output-schema violation is now `-32603` (a server fault) instead of `-32602`.
- **`ping` follows the session and authentication rules.** A handshake-era `ping` on `/mcp` without `MCP-Session-Id` now gets 400 like every request other than `initialize`, and `ping` no longer skips the `AuthenticationHandler` (the MCP authorization specification requires 401 for a missing or invalid token on every request). Use `GET /` as an unauthenticated health check.
- **`RequireInitializedSessions` is obsolete.** It always reads `true` and setting it has no effect; sessions come only from a successful `initialize`.
- **`AuthenticationHandler` may read the request body**; the body is buffered before the handler runs.
- **Resumable GET streams.** `GET /mcp` now starts with a priming event (an event ID, `retry`, and empty `data`) as MCP 2025-11-25 recommends, every message carries an event ID (`{streamId}-{n}`), and a client that reconnects with `Last-Event-ID` receives the messages it missed on that stream, never another stream's. New `SseReplayBufferSize` (default 100) and `SseRetryIntervalMs` (default 1000). A resumed stream takes over from the abandoned connection, which previously kept consuming the session's messages until a write failed; a message that connection had already taken is handed to the new one. Streams send `X-Accel-Buffering: no`.
- **`x-mcp-header` (2026-07-28).** `RegisterTool` rejects annotations the specification forbids, and a stateless `tools/call` whose `Mcp-Param-{Name}` headers are missing, extra, malformed, or different from the arguments gets 400 `-32020` before the tool runs. Base64 sentinel values are decoded strictly (for `Mcp-Name` too), integers are compared numerically and must be within the JavaScript safe range, an argument of the wrong type is left to input validation, and nullable primitive types (`["string","null"]`) may be annotated. New constants `McpProtocol.ParamHeaderPrefix` and `McpProtocol.HeaderAnnotationKeyword`.

### McpHttpClient
- Parses SSE per the event stream rules (optional space after `data:`, `id`, `retry`, comments, priming events). It reopens a closed GET stream with `Last-Event-ID` after the server's `retry` (or `SseReconnectDelayMs`), stops on HTTP 4xx or after `SseMaxReconnectAttempts` failures, and resumes a POST response stream that ends before its response. New `AutoReconnectSse`, `SseReconnectDelayMs`, `SseMaxReconnectAttempts`. `StopSse` now also stops a stream that is waiting to reconnect.
- Sends `MCP-Protocol-Version` on every request after `initialize`, also when the server issues no session, and declares the capabilities of registered handlers in the `clientCapabilities` of stateless requests.
- In stateless mode it removes tool definitions with invalid `x-mcp-header` annotations from `tools/list` results (logging a warning), mirrors annotated arguments into `Mcp-Param-{Name}` headers, and on `-32020` lists the tools again and retries once. `Mcp-Name` is taken from `params.name`/`params.uri` when no name is passed, and values with leading or trailing whitespace are Base64-encoded as required.

### Tests
- New suites `McpClients.ServerRequests` (9), `McpHttp.SseResumability` (4), and `Mcp.HeaderParameters` (7), and new `Mcp.SpecConformance` and `McpHttp.Advanced` cases; tests for the changed session, `ping`, and tool-error behavior were rewritten (572 in total).
- The README "Specification conformance" section now lists the known gaps that remain. `Test.McpServer` gained a `--probe-client` mode that sends requests to the client.

## v2.1.3
Closes the remaining MCP gaps and aligns A2A with the v1.0 wire format. Every MCP transport now serves `2026-07-28`, tool handlers can ask the user for input, `McpHttpClient` reads SSE responses, and A2A push configs and HTTP+JSON errors match the specification. Verified end to end with the MCP Inspector CLI 2.8.0, the official Python MCP SDK 2.2.0 (automatic, legacy, and 2026-07-28 modes over HTTP and stdio, including a Multi Round-Trip elicitation), Claude Code 2.1.281 (HTTP, authenticated HTTP, stdio), and the official A2A Python SDK 1.1.5 as a client of Voltaic (JSON-RPC, HTTP+JSON, gRPC; 36 checks) and as a server for Voltaic's clients (JSON-RPC, HTTP+JSON; 11 checks).

### MCP
- **`2026-07-28` on stdio, TCP, and WebSocket.** These servers served only the handshake-era revisions. A request whose `params._meta["io.modelcontextprotocol/protocolVersion"]` names `2026-07-28` is now served statelessly: `server/discover` is registered, results carry `resultType` and, where cacheable, `ttlMs`/`cacheScope`, and an unknown `_meta` version gets `-32022` with the supported list. Requests without that field and `initialize` are unchanged, so one server serves both eras. The official Python SDK's stdio `auto` mode, which probes with `server/discover`, now negotiates `2026-07-28`.
- **Multi Round-Trip Requests reach tool handlers.** New `McpToolCallContext` (ambient, like `RpcCallContext`) gives a handler the client's `InputResponses`, the echoed `RequestState`, `IsRetry`, and `CanRequestInput`. Before, a handler returning `McpInputRequiredResult` could never see the answers, so every retry asked again. Works on every transport.
- **Input requests never reach handshake-era clients.** A handler that returns `McpInputRequiredResult` to a handshake-era caller now produces a tool result with `isError: true` explaining that the tool needs `2026-07-28`; the client previously received a result it could not parse.
- **`McpHttpClient` reads SSE responses to POST.** The Streamable HTTP specification lets servers answer a POST with `text/event-stream` and requires clients to accept it; `McpHttpClient` failed against such servers (for example the official Python SDK). It now reads the stream as it arrives, raises notifications through `NotificationReceived`, and completes with the response whose `id` matches.

### A2A
- **Push notification configs use the flat v1.0 shape.** `TaskPushNotificationConfig` and `CreateTaskPushNotificationConfigRequest` are written with `url`, `token`, and `authentication` at the top level (plus `id`, `taskId`, and `tenant`), as A2A v1.0 defines; they were nested under `pushNotificationConfig`/`config`, which the official SDKs rejected. Get and delete requests name the configuration with `id` instead of `configId`. The older shapes are still read.
- **`ListTaskPushNotificationConfigs`.** `A2AProtocol.ListTaskPushNotificationConfig` is now the v1.0 method name (plural). Servers accept both names (`A2AProtocol.ListTaskPushNotificationConfigLegacy`).
- **HTTP+JSON errors are `google.rpc.Status`.** Errors carry `code`, `status`, `message`, and an `ErrorInfo` detail whose `reason` names the A2A error (for example `TASK_NOT_FOUND`, domain `a2a-protocol.org`). `A2AHttpJsonClient` maps the reason back to `A2AErrorCode`, so a missing task from the official SDK server is `TaskNotFound` rather than a generic error; it still reads the body that Voltaic 2.1.2 and earlier sent.
- **`A2AGrpcServer` push settings.** `PushNotificationUrlValidator`, `PushNotificationTimeoutMs`, and `PushNotificationMaxAttempts` are now exposed, as on `A2AHttpServer`; before, a gRPC server could not allow a webhook host or change delivery settings.
- **`localhost` gRPC connects without a two-second delay.** Watson binds one address, so a server on `localhost` listened on `127.0.0.1` only, and clients that try `::1` first (including `HttpClient`) waited about two seconds on Windows for every new connection. A `localhost` host name now also listens on `::1`, and `*`/`+` also on `::`; the IPv6 listener is best effort and is logged when it cannot bind.
- **`A2AGrpcServer.Stop` releases the port.** Stopping cancelled the start token before stopping Watson; Watson's accept loop then marked itself stopped, its `Stop` threw, and the listening socket stayed bound, so a restart on the same port could fail. Watson is now stopped directly, and cancelling the `StartAsync` token calls `Stop`. `StartAsync` with an already-cancelled token throws `OperationCanceledException`.

### Tests
- New `McpStreams.Stateless` suite (stdio, TCP, WebSocket), and new `Mcp.SpecConformance` and `A2A.Hardening` cases for everything above (549 in total). The A2A suite runs in about 7 seconds instead of 60, now that gRPC cases no longer wait for the IPv6 fallback.

## v2.1.2
Fixes the remaining deviations from the MCP and A2A specifications, relaxes checks that were stricter than the specifications where that costs no safety, completes A2A push notifications, and hardens `A2AGrpcServer`. Every public type and member is now documented, and missing documentation fails the build. Verified end to end with the MCP Inspector CLI 2.8.0, the official Python MCP SDK 2.2.0 (automatic, legacy, and 2026-07-28 modes over HTTP; stdio), and Claude Code 2.1.281 (HTTP, authenticated HTTP, stdio).

### MCP fixes
- **Invalid tool arguments are tool execution errors.** A `tools/call` whose arguments fail the input schema now returns a result with `isError: true` and a message naming the problem, as the 2025-11-25 and 2026-07-28 specifications require, so the model can correct itself. Before, it was a JSON-RPC `-32602` protocol error. The handler still never runs. Unknown tools and malformed requests remain protocol errors. Found by testing with the official Python SDK.
- **`initialize` with an unknown version negotiates.** The specification requires a server to answer with a version it supports; Voltaic answered `-32602`. It now answers with `MaximumHandshakeProtocolVersion`, on every transport.

### MCP relaxations (no loss of safety)
- A missing `Accept` header counts as `*/*`, and media ranges such as `application/*` match.
- `POST /mcp` without `Content-Type` is accepted when there is no `Origin` header (a non-browser client). Browser requests without it still get 415.
- On `2026-07-28`, notification POSTs no longer require `MCP-Protocol-Version` or `Mcp-Method`; the revision defines no header rules for notifications. Headers that are present must still match.
- CORS preflights from allowed origins get back the header names they request (valid tokens only), so custom headers such as `X-API-Key`, `Mcp-Param-*`, and tracing headers work. `WWW-Authenticate` is added to `Access-Control-Expose-Headers` (`McpHttpServer` and `A2AHttpServer`) so browser clients can read OAuth challenges.

### A2A fixes
- **Push notifications are delivered.** `A2AHttpServer` (and `A2AGrpcServer`, which shares its engine) now POSTs every task event, as a `StreamResponse` with `Content-Type: application/a2a+json`, to each webhook registered for the task, with `Authorization: {scheme} {credentials}` and `X-A2A-Notification-Token`. Deliveries are ordered per webhook, time out after `PushNotificationTimeoutMs` (default 10 s), and are retried with exponential backoff up to `PushNotificationMaxAttempts` (default 3). A config in `SendMessageConfiguration` is registered before the handler runs. Before, configs were stored but nothing was ever sent.
- **Webhook SSRF protection** (A2A security guidance): webhook URLs must be `http`/`https` without user information and must not target `localhost` or loopback, private, link-local, carrier-grade NAT, or multicast addresses. The check is repeated at connect time against the resolved addresses, which defeats DNS rebinding; redirects are not followed and no proxy is used. `PushNotificationUrlValidator` replaces the policy.
- Push config operations on a task that does not exist return `TaskNotFound`, as the specification lists; a missing configuration returns `TaskNotFound` naming the configuration (it named the task before). A missing URL or task ID is `InvalidParams`.
- JSON-RPC `DeleteTaskPushNotificationConfig` swallowed every error; errors now reach the caller.
- `SendMessageConfiguration.PushNotificationConfig` is serialized as `taskPushNotificationConfig`, the A2A v1.0 name; the older `pushNotificationConfig` is still read.
- JSON-RPC errors are returned with HTTP 200 and the JSON-RPC error body (the JSON-RPC-over-HTTP convention); they were 400/404, which made Voltaic's own `A2AClient` throw `HttpRequestException` instead of `A2AProtocolException`. `A2AClient` now reads a JSON-RPC error body whatever the status. HTTP+JSON errors follow the A2A mapping (404, 500 for internal errors, 400).
- Internal errors (exceptions other than `A2AProtocolException`) are reported to clients as a generic "Internal error" on the JSON-RPC, HTTP+JSON, and gRPC bindings; the details go to the `Log` event. Before, the exception message was sent to the caller.

### A2A gRPC server hardening
- **Security:** `GET /extendedAgentCard` required no authentication on `A2AGrpcServer`, handing the authenticated extended card to anyone. Only the public card is now exempt, as on `A2AHttpServer`.
- `OriginPolicy` and `RestrictToLoopbackClients` (default on for loopback host names), as on the other HTTP servers.
- `AuthenticationResult.Headers` (for example `WWW-Authenticate`) are written on authentication failures.
- Protobuf parse errors map to `INVALID_ARGUMENT` and cancellations to `CANCELLED` instead of `INTERNAL`.

### Lifecycle and robustness
- `A2AHttpServer` and `A2AGrpcServer` can be started again after `Stop()`; `Stop()` waits for the accept loop; starting a disposed server throws `ObjectDisposedException`.
- `InMemoryA2ATaskStore.SaveTaskAsync` throws `ArgumentNullException` for a null task (it threw `NullReferenceException`), and `ListTasksAsync(null)` lists everything.

### Added
- `A2AHttpServer.PushNotificationUrlValidator`, `PushNotificationTimeoutMs`, `PushNotificationMaxAttempts`; `A2AGrpcServer.OriginPolicy`, `RestrictToLoopbackClients`; `A2AProtocol.NotificationTokenHeader`.
- XML documentation for every public A2A type and member (409 members had none), and `CS1591` (missing documentation) is now a build error for the library.
- Touchstone cases for all of the above: the `A2A.Hardening` suite (13 cases) and 6 more `Mcp.SpecConformance` cases (521 in total).

## v2.1.1
A specification-conformance patch, found by reviewing Voltaic against the published MCP `2025-11-25` and `2026-07-28` specifications.

### Fixed
- **Client-sent JSON-RPC responses get `202 Accepted`.** A JSON-RPC response or error POSTed to `/mcp` or `/rpc` was treated as a request and answered with `200` and a `-32601` error; the Streamable HTTP specification requires `202` with no body (or an HTTP error status). Such messages are now accepted and dropped, since Voltaic sends no requests to clients. On `/mcp` without a session they still get 400. In a batch, response entries are skipped, and a batch of only responses and notifications gets `202`. A malformed batch now gets a single parse error instead of an empty array.
- **Header-less requests assume `2025-03-26`.** When a handshake-era request has no `MCP-Protocol-Version` header and no negotiated session version, the server now assumes `2025-03-26`, as the specification requires, instead of `2025-11-25`. This affects the batching rule for such requests and the no-signal result of `McpVersionResolver.Resolve`. A session's negotiated version still takes precedence.
- **Stateless requests must carry the `_meta` protocol version.** A `2026-07-28` request whose body has no `params._meta["io.modelcontextprotocol/protocolVersion"]` is now rejected with `400` and `-32020` (HeaderMismatch), because the specification requires the `MCP-Protocol-Version` header to match it. Notifications are exempt. `McpHttpClient` and Claude Code already send it.

### Added
- `McpHttpServer.ProtectedResourceMetadata` and `McpProtectedResourceMetadata`: OAuth 2.0 Protected Resource Metadata (RFC 9728), served without authentication at `/.well-known/oauth-protected-resource` and at that path followed by the MCP endpoint path. The MCP authorization specification requires OAuth-protected servers to publish it. The setter rejects metadata without a resource or an authorization server.
- `McpProtocol.HeaderlessProtocolVersion` (`2025-03-26`) and `McpProtocol.ProtectedResourceMetadataPath`.
- The `Mcp.SpecConformance` Touchstone suite (10 cases; 503 in total).

### Documentation
- The README has a new "Specification conformance" section listing deliberate differences and unimplemented optional features, and a new "OAuth and protected resource metadata" section.
- Corrected the `AuthenticationHandler` documentation (README and XML): the handler runs for `ping`, and requests without a handler are still subject to the origin and loopback checks.
- The README now states that `/rpc` and `/events` are Voltaic-specific endpoints, not the deprecated 2024-11-05 HTTP+SSE transport.

## v2.1.0
A security release (reports: `archive/BUG_TO_FIX.md`, `archive/AUTH_BUGS.md`). It fixes handshake sessions being created for requests that never initialized, and closes the ways a web page in the user's browser, or another host on the network, could reach a Voltaic server the developer believed was local-only. Defaults change as a result; see "Upgrading to v2.1.0" in [UPGRADING.md](UPGRADING.md) for the one-line fixes.

### Security fixes
- **Browser origins are validated** on `McpHttpServer`, `McpWebsocketsServer`, and `A2AHttpServer`, as the MCP Streamable HTTP specification requires. Before, any page could call tools with a preflight-free `text/plain` POST and read the result, because every response carried `Access-Control-Allow-Origin: *`, and any page could open a WebSocket (browsers do not apply CORS to WebSockets). Requests without an `Origin` header (non-browser clients) and loopback origins (`http(s)://localhost`, `127.0.0.0/8`, `[::1]`, any port) are allowed; every other origin gets 403 with no CORS headers, before preflight handling and authentication. Configure with the new `OriginPolicy` property (`AllowedOrigins`, `AllowLoopbackOrigins`, `OriginValidator`).
- **CORS echoes the allowed origin** instead of `*`, adds `Vary: Origin`, and uses an explicit `Access-Control-Allow-Headers` list (which, unlike `*`, covers `Authorization`). `/events` no longer hard-codes `*`. An `Access-Control-Allow-Origin` entry in `CorsHeaders` is ignored.
- **Servers bound to a loopback name serve loopback clients only.** On Windows, `HttpListener` (http.sys) serves a `localhost` prefix on every interface and routes by the `Host` header, so a LAN client could reach a "localhost" server by sending `Host: localhost`. The new `RestrictToLoopbackClients` property (default true for `localhost`, `127.x.x.x`, and `::1`) rejects non-loopback remote addresses with 403 on `McpHttpServer`, `McpWebsocketsServer`, and `A2AHttpServer`.
- **Handshake sessions are created only by a successful `initialize`** (`McpHttpServer`, `/mcp` and `/rpc`). Before, a session was registered and returned for a rejected `initialize`, for any request without a session, and for any client-chosen `MCP-Session-Id`, which was adopted as-is. Now: a rejected `initialize` creates nothing; `POST /mcp` without a session gets 400 (`-32600`) except `initialize` and `ping` (a sessionless `ping` is answered without creating a session); `POST /rpc` without a session runs on a temporary connection with no session header; an unknown, expired, or terminated session ID gets 404 (`-32001`, via the new `McpProtocolException.SessionNotFound()`) on every endpoint.
- **Sessions are bound to the authenticated principal** that created them. Another principal presenting the ID gets 404.
- **`McpWebsocketsServer` supports authentication.** The new `AuthenticationHandler` (same delegate as `McpHttpServer`) runs on the upgrade request; the caller is stored in the new `ClientConnection.Caller` and is the ambient `RpcCallContext.Current` for every request on the socket. Before, the caller was always null on WebSocket and the transport could not be authenticated at all.
- **The TCP framing parser is strict.** `MessageFraming` accepts only `Content-Length` (once, digits only) and `Content-Type` header lines, enforces the 1024-byte header limit on complete headers, and fails fast on anything else. Before, it skipped unknown lines, so an HTTP request from a browser `fetch()` with a matching `Content-Length` ran methods on `JsonRpcServer` and `McpTcpServer`.
- **`POST /mcp` requires `Content-Type: application/json`** (415 otherwise), removing the preflight-free `text/plain` path even for allowed origins.

### Added
- `OriginPolicy` and `LoopbackAddresses` in `Voltaic.Core`.
- `OriginPolicy` and `RestrictToLoopbackClients` on `McpHttpServer`, `McpWebsocketsServer`, and `A2AHttpServer`.
- `McpHttpServer.RequireInitializedSessions` (default true). Set it to false to serve clients that open a session with a request other than `initialize`, such as `McpHttpClient` from Voltaic 2.0.0 and earlier: any successful sessionless request is then issued a new session. Unknown IDs are still rejected in both modes.
- `McpWebsocketsServer.AuthenticationHandler`, `ClientConnection.Caller`, and `McpWebsocketsClient.SetRequestHeader(name, value)`.
- `AuthenticationResult.Headers`, written on rejections by `McpHttpServer`, `McpWebsocketsServer`, and `A2AHttpServer`, and `AuthenticationResult.BearerChallenge(resourceMetadataUrl, error, errorDescription, errorMessage)`, which builds a 401 with an RFC 6750 `WWW-Authenticate: Bearer` challenge.
- `ClientConnection.MarkActivity()`. HTTP sessions are marked active on every request and on SSE keep-alives, so `SessionTimeoutSeconds` now expires only idle sessions (before, only notification traffic counted).
- `McpProtocolException.SessionNotFound()` and `McpProtocolException.SessionRequired()`.
- Touchstone suites `McpHttp.Sessions`, `Security.Policies`, `Security.HttpServers`, `Security.WebSocket`, and `Security.Framing` (65 new cases; 493 in total). Every negative security case was confirmed to fail with its protection disabled.

### Changed
- `McpHttpClient.ConnectAsync` and `ConnectStreamableAsync` perform the MCP handshake (`initialize`, then `notifications/initialized`) instead of a `ping`, report `ClientName`/`ClientVersion` in `clientInfo`, and adopt the negotiated protocol version in `ProtocolVersion`. Connecting fails when `initialize` returns an error.
- On an authenticated `McpHttpServer`, the `AuthenticationHandler` now also runs for `ping`: an authenticated ping carries its caller (and can use that caller's session); a ping that fails authentication is still answered, without a caller.
- The `?session=` query parameter is accepted only on GET streams (`/events`, `GET /mcp`), keeping session IDs out of URLs and logs for POST and DELETE.
- `/events` distinguishes a missing session (400) from an unknown one (404).
- Negotiated session versions are released when a session is removed.

### Tests
- The test fixtures start servers without `Task.Run`, so readiness probes no longer hit a closed port. A refused loopback connection costs about 500ms on Windows; the suite now runs in about 37 seconds instead of about 130.

## v2.0.0
A breaking release. MCP servers built on Voltaic now publish only the tools the host application registers, answer `ping` the way the MCP specification requires, and invoke tools only through `tools/call`. See [MIGRATE_V1_TO_V2.md](MIGRATE_V1_TO_V2.md) for step-by-step upgrade instructions. The design notes are in `archive/DEFAULT_TOOL_FIX.md`.

### Breaking changes
- **Protocol methods and demo tools are separated.** Every MCP server (`McpHttpServer`, `McpTcpServer`, `McpServer`, `McpWebsocketsServer`) now always registers the MCP protocol methods. The constructor parameter `includeDefaultMethods` (default `true`), which controlled protocol methods and demo tools together, is replaced by `includeDiagnosticTools` (default `false`), which controls only the `echo` and `getTime` diagnostic tools. In v1.x, turning off the demo tools also turned off `initialize`, `tools/list`, and every other protocol method.
- **Demo tools are no longer published by default.** `tools/list` returns only the application's tools. The `ping` tool is gone (`ping` is a protocol method), and `getSessions` (HTTP) and `getClients` (TCP, WebSocket) are removed. `getSessions` returned every active `Mcp-Session-Id`, which was enough for one caller to end or read another caller's session, including across tenants on an authenticated server.
- **`ping` returns `{}`.** The protocol `ping` is now served by its own handler, returns `McpEmptyResult` (`{}`, plus `resultType: "complete"` under `2026-07-28`), and can no longer be replaced by a tool. In v1.x it returned the demo tool's `"pong"`, which is not a valid MCP result. A v1.x `McpHttpClient` cannot connect to a v2.0.0 server, because its connection probe requires `"pong"`.
- **The `ping` authentication bypass covers only the protocol handler.** In v1.x an application tool named `ping` was also reachable without authentication on `McpHttpServer`. Tools are now always authenticated.
- **Tools are invoked only through `tools/call`.** `RegisterTool` no longer also registers the tool as a bare JSON-RPC method, so a client can no longer skip `tools/call` and its input and output schema validation. A bare call to a tool name returns `-32601`.
- **Tool input schemas enforce `additionalProperties` and `patternProperties`.** `additionalProperties: false` rejects undeclared arguments with `-32602` and names the property; an `additionalProperties` schema validates undeclared arguments; `patternProperties` names are allowed and validated. v1.x ignored these keywords, so a misspelled argument was dropped silently. Schemas without them behave as before.
- **`RegisterBuiltInMethods()` is replaced** by `RegisterProtocolMethods()` and `RegisterDiagnosticTools()` on `McpHttpServer`, `McpTcpServer`, and `McpWebsocketsServer`, and by `RegisterDiagnosticMethods()` on `JsonRpcServer`.
- **`JsonRpcServer` diagnostic methods are opt-in.** The `includeDefaultMethods` parameter (default `true`) is replaced by `includeDiagnosticMethods` (default `false`), which registers `ping` (still `"pong"` on plain JSON-RPC), `echo`, `getTime`, and `add`. `getClients` is removed.

### Added
- `UnregisterTool(string name)` on `McpHttpServer`, `McpTcpServer`, `McpServer`, and `McpWebsocketsServer`. Returns `true` when a tool was removed. Like `RegisterTool`, it does not notify clients; call `NotifyToolsChanged()`/`NotifyToolsChangedAsync()` afterwards.
- `PingAsync(...)` on `McpHttpClient`, `McpClient`, and `McpWebsocketsClient`. It accepts any successful result, so it works against v2.0.0 servers (`{}`) and v1.x servers (`"pong"`). `McpHttpClient.ConnectAsync` and `ConnectStreamableAsync` use it.
- The `Mcp.DiagnosticTools` and `Mcp.SchemaValidation` Touchstone suites (19 cases), covering both directions: protocol methods without diagnostic tools on every transport, opt-in diagnostics, `ping` result shape under handshake and stateless revisions, the authentication bypass, a tool named `ping`, bare tool calls, `UnregisterTool`, the client against a `"pong"` server, and `additionalProperties`/`patternProperties`. The Claude Code 2.1.x stateless replay now also asserts that `tools/list` contains exactly the application's tools (428 cases in total).

### Fixed
- Fixed the `McpHttpServer` JSON-RPC endpoint (`/rpc` by default) ignoring the stateless `2026-07-28` revision. `server/discover` advertises that revision on every endpoint, so a client such as Claude Code that chose it and sent requests to `/rpc` received results without `resultType` and rejected `tools/list`. The JSON-RPC endpoint now resolves the protocol version the same way as the MCP endpoint and serves stateless-era requests without a session. Requests without a protocol-version header or stateless routing headers keep the existing JSON-RPC behavior.
- Added `McpVersion.StatelessResults` cases that replay the Claude Code 2.1.x sequence against the JSON-RPC endpoint with and without authentication, reject a stateless request missing `Mcp-Method` there, and confirm plain JSON-RPC requests are unchanged.

### Samples and test applications
- `Sample.McpServer` publishes only its own tools and no longer overrides `ping`.
- `Test.McpServer`, `Test.McpHttpServer`, and `Test.McpWebsocketsServer` enable the diagnostic tools explicitly; `Test.JsonRpcServer` enables the diagnostic methods. Their help text reflects the v2.0.0 surface.

## v1.1.0
Fixes MCP clients on the stateless `2026-07-28` revision, such as Claude Code 2.1.x, seeing zero tools from Voltaic MCP servers. Confirmed end to end against Claude Code 2.1.281 over Streamable HTTP, with and without an `AuthenticationHandler`.

v1.0.0 was published to NuGet by mistake and is superseded by this release. Upgrade from 0.7.x or 1.0.0 directly to v1.1.0. The alpha label no longer applies to Voltaic.

- Fixed stateless (`2026-07-28`) results missing the required `resultType`. Clients such as Claude Code open with `server/discover`, choose `2026-07-28`, and reject any result without it, so `tools/list` failed and no tools appeared. Every built-in result served under that revision now carries `resultType: "complete"`. Handler-supplied `input_required` and `task` values are never overwritten.
- Fixed stateless cacheable results missing the required `ttlMs` and `cacheScope`. `tools/list`, `resources/list`, `resources/templates/list`, `prompts/list`, `resources/read`, and `server/discover` now carry them. Configured `ListCacheTtlMs`/`ListCacheScope` values are used when set; otherwise the conservative defaults `ttlMs: 0` and `cacheScope: "private"` apply.
- Fixed `McpHttpServer` sending authenticated requests (`AuthenticationHandler` set) down a separate path that skipped version resolution, stateless routing, the batching gate, and session-version tracking. Authenticated and unauthenticated requests now share one pipeline. This also fixes a leak: on authenticated servers every stateless request used to create a server session that was never used again.
- Fixed `initialize` agreeing to the stateless `2026-07-28` revision, which defines no `initialize` and no sessions. `initialize` now negotiates at most the newest handshake-era revision (`2025-11-25`) on every transport (HTTP, stdio, TCP, WebSocket), including when a `2026-07-28` protocol header accompanies it or the server's `ProtocolVersion` default is set to `2026-07-28`.
- `server/discover` no longer advertises `listChanged` or `resources.subscribe`. Under `2026-07-28` these are delivered through `subscriptions/listen`, which Voltaic does not implement yet, so advertising them made clients poll a method that returned "Method not found". Handshake-era `initialize` still advertises and delivers them.
- Added `McpProtocol.NegotiateHandshakeVersion(requested, maximum)`, `McpProtocol.NewestHandshakeProtocolVersion`, and `McpProtocol.IsHandshakeVersion(version)`. `McpProtocol.NegotiateVersion` is unchanged and documented as era-agnostic.
- Added `MaximumHandshakeProtocolVersion` to `McpHttpServer`, `McpServer`, `McpTcpServer`, and `McpWebsocketsServer`. It defaults to `2025-11-25`, and the setter throws `ArgumentException` for a stateless-era or unknown revision; null restores the default.
- Added `McpResult.ResultType` (omitted from the wire when null) and the `McpResult.ResultTypeComplete`/`ResultTypeInputRequired`/`ResultTypeTask` constants. `McpDiscoverResult`, `McpInputRequiredResult`, `McpCreateTaskResult`, and `McpTaskAck` now inherit the property and set their value in the constructor. Their `ResultType` changed from `string` to `string?`.
- Added `McpEmptyResult`, which replaces the anonymous `{}` results of `ping`, `resources/subscribe`, `resources/unsubscribe`, `logging/setLevel`, and the notification handlers. It still serializes to `{}` under handshake-era revisions.
- Behavior change: a custom `RegisterMethod` handler that returns an `McpResult` subclass is stamped under `2026-07-28`. Plain objects are serialized unmodified, as documented on `RegisterMethod`.
- Added the `McpHttp.Server.Negotiation`, `McpVersion.StatelessResults`, and `McpHttp.Server.AuthParity` Touchstone suites, plus transport-parity cases for stdio, TCP, and WebSocket (405 cases in total, all passing on the console, xUnit, and NUnit runners under `net8.0` and `net10.0`). The regression cases replay the exact Claude Code 2.1.x request sequence with and without authentication.

## v0.7.1
- Extended authenticated-caller propagation to the A2A servers, mirroring the MCP work in v0.7.0
- `A2ARequestContext` now exposes `Principal` and `Claims`, copied from the server's `AuthenticationHandler` result before the `IA2AAgentHandler` runs, so agents can authorize per-caller (scope reads, gate writes) using the identity that authenticated the request
- Populated over both A2A transports: `A2AHttpServer` (JSON-RPC and HTTP+JSON) and `A2AGrpcServer` (which delegates to the HTTP endpoint). Because the caller cannot be threaded through the shared public methods without changing their signatures, an internal request-scoped bridge carries it from each auth site to context construction, where it is copied onto the context so it survives the background handler task and streaming loop
- Additive and backward compatible: `Principal`/`Claims` are null when no `AuthenticationHandler` is configured and for public Agent Card requests; existing `IA2AAgentHandler` implementations are unaffected
- Added positive and negative Touchstone cases: the caller reaches the agent context over A2A HTTP and gRPC, and the context carries no identity when unauthenticated

## v0.7.0
- Added `Voltaic.Core.RpcCallContext`, an ambient (`AsyncLocal`), request-scoped context that carries the authenticated caller's `Principal` and read-only `Claims` into MCP/JSON-RPC method and tool handlers
- `McpHttpServer` now populates `RpcCallContext.Current` immediately after a successful `AuthenticationHandler` result and restores the prior value when the request ends (via an `IDisposable` scope), so the identity flows untouched down the awaited dispatch chain into `tool.Handler` without any handler-signature change
- `RpcCallContext.Current` is `null` when no `AuthenticationHandler` is configured, on transports that do not authenticate, and for requests that bypass authentication (for example `ping`); concurrent requests on independent async flows never observe one another's context
- Added optional explicit-context registration overloads on `JsonRpcServer`, `McpServer`, `McpHttpServer`, `McpTcpServer`, and `McpWebsocketsServer`: `RegisterMethod`/`RegisterTool` variants whose handler receives `Func<RpcParameters?, RpcCallContext?, CancellationToken, Task<object>>` and forward `RpcCallContext.Current`
- Fully additive and backward compatible: all existing `RegisterMethod`/`RegisterTool` overloads compile and behave unchanged, and handlers that ignore the caller are unaffected
- Added the `McpHttp.Server.CallContext` Touchstone suite with positive and negative cases (context reflects the auth result inside a `tools/call` handler, is null without an `AuthenticationHandler`, is null on the pre-auth `ping` bypass, isolates concurrent callers, and flows through the explicit-context overload)

## v0.6.0
- Began multi-version MCP support spanning all five published protocol revisions: `2024-11-05`, `2025-03-26`, `2025-06-18`, `2025-11-25`, and the stateless `2026-07-28`
- Added a version registry and era model (`McpProtocol` registry, `McpProtocolVersionInfo`, `McpProtocolEra`) that records each revision's era (handshake or stateless) and transport traits (sessions, batching, required protocol-version header, header routing)
- Added `McpProtocol.NewestProtocolVersion` (`2026-07-28`) alongside `LatestProtocolVersion`, which remains `2025-11-25` as the default handshake version so existing servers and clients are unaffected
- Added a deterministic version/era resolver (`McpVersionResolver`, `McpResolvedVersion`) that selects a revision from the `MCP-Protocol-Version` header, the request-body `_meta`, or structural cues, and rejects header/body disagreements
- Added stateless-era protocol error factories with the specification's codes: `HeaderMismatch` (`-32020`), `MissingRequiredClientCapability` (`-32021`), and `UnsupportedProtocolVersion` (`-32022`, carrying the supported-version list)
- Added additive protocol models: `server/discover` result (`McpDiscoverResult`), Multi Round-Trip Requests (`McpInputRequest`, `McpInputRequiredResult`), cacheable list/read results (`ttlMs`/`cacheScope`), the `2026-07-28` tasks extension (`McpTask`, `McpCreateTaskResult`, `McpUpdateTaskParams`, `McpTaskAck`, `McpTaskStatus`), and the `2025-11-25` experimental in-core tasks (`McpInCoreTask`, `McpCreateInCoreTaskResult`, `McpTaskAugmentation`, `McpListTasksResult`)
- Added `extensions` to client and server capability models for extension negotiation
- Implemented the stateless `2026-07-28` Streamable HTTP transport alongside the handshake transport, selected by the resolver: single POST endpoint, `Mcp-Method`/`Mcp-Name`/`Mcp-Param-*` routing-header validation (Base64 sentinel decoding), header/body version-match enforcement, `server/discover`, Multi Round-Trip Requests emission on `tools/call`, cacheable list/read results (`ttlMs`/`cacheScope`), notification `202`, and unknown-method `404`/`-32601`
- Added the stateless client surface to `McpHttpClient` (`ConnectStatelessAsync`, `DiscoverAsync`, `SendStatelessAsync`, `CallStatelessAsync<T>`, `CallToolStatelessAsync` with the MRTR retry loop, and `ClientName`/`ClientVersion`/`IsStateless`)
- Enforced version-gated JSON-RPC batching: batches are accepted for `2024-11-05` and `2025-03-26` and rejected (`-32600`) for `2025-06-18` and later, keyed on the session's negotiated version
- **Breaking:** removed all `System.Text.Json` document-object-model types (`JsonElement`/`JsonDocument`/`JsonNode`/`JsonObject`/`JsonArray`) from the entire codebase. MCP/JSON-RPC handlers now receive `Voltaic.Core.RpcParameters` (raw JSON + `Deserialize<T>()` + `Utf8JsonReader`-based scalar accessors) instead of `JsonElement?`; the `JsonRpcServer` value tuple became `RpcMethodInvocation`; schema validation, A2A models/wire, and all response parsing were rewritten DOM-free. `var` and tuples remain zero across the codebase
- Added discrete positive and negative end-to-end Touchstone suites for every revision (`Mcp.Version.2024-11-05` … `Mcp.Version.2026-07-28`) plus `McpVersion.Resolver`/`Models`/`Discovery`/`Stateless`/`StatelessClient`, covering negotiation, core operations, batching policy, routing/header validation, MRTR, and discovery, through the console, xUnit, and NUnit runners
- Green on `net8.0` and `net10.0` across all three runners

## v0.5.1
- Documentation fixes; no code changes from v0.5.0
- Corrected the README to reference the current version (v0.5.1) instead of v0.4.0

## v0.5.0
- Added `McpHttpClient.SetRequestHeader(name, value)` so HTTP and Streamable-HTTP MCP clients can attach authentication headers — a bearer `Authorization` header or a custom API-key header (for example `X-API-Key`) — applied to every request the client sends, including the connection handshake (ping) and the SSE GET stream
- Passing a null or empty value removes a previously set header; header names are matched case-insensitively
- Additive and backward compatible: clients that set no header behave exactly as before
- Added `McpHttp.Client.Auth` Touchstone suite proving configured headers reach the server (verified through the server's `AuthenticationHandler`) and that removed or omitted headers stay off the request

## v0.4.0
- Breaking pre-1.0 namespace change: moved shared JSON-RPC/core APIs to `Voltaic.Core` and MCP APIs to `Voltaic.Mcp`
- Added `Voltaic.A2A` for A2A v1.0 Agent Card models, task/message/artifact models, security declarations, push notification config models, and protocol errors
- Added dependency-light `A2AClient` for JSON-RPC over HTTP with `A2A-Version: 1.0` and SSE streaming support
- Added dependency-light `A2AHttpJsonClient` for the A2A HTTP+JSON binding without depending on ASP.NET Core or `System.Net.ServerSentEvents`
- Added dependency-light `A2AGrpcClient` and Watson-backed `A2AGrpcServer` for A2A gRPC over HTTP/2 without ASP.NET Core
- Added `A2ACardResolver` for `/.well-known/agent-card.json` discovery
- Added `A2AHttpServer` on `HttpListener` with public and extended Agent Cards, JSON-RPC, HTTP+JSON REST routes, SSE streaming, task projection, in-memory task storage, live task subscriptions, CORS, optional auth, push notification config storage, and return-immediately handling
- Added `IA2AAgentHandler`, `A2AAgentEventQueue`, `A2ATaskUpdater`, `IA2ATaskStore`, and `InMemoryA2ATaskStore` for direct-style agent implementation
- Added official `a2a-dotnet` compatibility coverage based on inspected source commit `8fe65cfaa65a72b2d63bc9bef2e2d32fddc12a18`, including JSON-RPC method/envelope/header checks, HTTP+JSON route/body checks, official-style server request acceptance, and SSE parsing
- Added A2A Touchstone suites covering serialization, Agent Card discovery, JSON-RPC, HTTP+JSON, gRPC, streaming, task lifecycle, push notification config CRUD, extended Agent Cards, return-immediately behavior, and compatibility oracle checks
- Added `Sample.A2AServer`, `Test.A2AServer`, and `Test.A2AClient`
- Reorganized library source under `src/Voltaic/Core`, `src/Voltaic/Mcp`, and `src/Voltaic/A2A`, including A2A protobuf definitions under `src/Voltaic/A2A/Protos`
- Updated README, package metadata, API coverage documentation, and source-layout tests for the new namespace layout and A2A support

## v0.3.0
- Updated package version and MCP default protocol version to `2025-11-25`, while retaining `2025-03-26` negotiation support
- Added shared MCP endpoint infrastructure for tools, resources, prompts, capability reporting, pagination, and protocol validation errors
- Expanded `ToolDefinition` metadata and added `McpToolCallResult` support for structured content and full tool-call result returns
- Added resource models and server registration APIs for static resources, resource templates, `resources/list`, `resources/templates/list`, and `resources/read`
- Added prompt models and server registration APIs for `prompts/list`, `prompts/get`, and required prompt argument validation
- Added completion provider APIs and `completion/complete` handling for prompt and resource completions
- Added MCP utility models and handlers for `logging/setLevel`, `notifications/cancelled`, `notifications/progress`, and `notifications/message`
- Added lightweight JSON Schema validation for common tool input and structured-output schema cases
- Tightened Streamable HTTP behavior for required `Accept` headers, `MCP-Protocol-Version`, notification `202 Accepted` responses, and terminated-session `404` responses
- Added MCP resource/prompt/tool notification helpers for HTTP, TCP, and WebSocket transports where server-to-client notifications are available
- Added Touchstone-based shared test descriptors plus console, xUnit, and NUnit runners under `src/`
- Expanded `Test.Shared` into a 253-case matrix covering public API validation, JSON-RPC TCP integration, Streamable HTTP behavior, MCP registry operations, model serialization, framing edge cases, client connection lifecycle, auth/CORS/session behavior, stdio subprocess integration, and TCP/WebSocket MCP parity
- Added protocol-level HTTP tests covering initialize, unsupported versions, tools, resources, templates, prompts, SSE notification delivery, and JSON result export
- Updated `Sample.McpServer` and README with structured-output, resource, template, prompt, Streamable HTTP, authentication, and Touchstone testing examples

## v0.2.0
- Fixed Streamable HTTP `/mcp` and legacy `/events` SSE connections so they emit an immediate `: connected` prelude and flush as soon as the stream is established
- Fixed idle SSE heartbeat behavior by restoring keep-alive comments (`: keep-alive`) when no notifications are queued
- Added raw `HttpClient` regression tests that verify immediate SSE liveness and keep-alive delivery on the wire
- Breaking change: `ClientConnection.DequeueAsync(CancellationToken)` now throws `OperationCanceledException` when cancelled instead of returning `null`
- Clarified Streamable HTTP client usage and endpoint documentation in the README

## v0.1.11
- Fixed IDisposable implementation across all 9 disposable classes to follow the full Dispose pattern
- All classes now implement `protected virtual void Dispose(bool disposing)` with `GC.SuppressFinalize(this)`
- Added `_IsDisposed` guard flags to prevent double-disposal in all classes
- Fixed double-disposal bugs in JsonRpcClient, McpClient, and McpWebsocketsClient where `Disconnect()`/`Shutdown()` previously disposed resources that `Dispose()` also disposed
- Fixed listener disposal in JsonRpcServer, McpHttpServer, and McpWebsocketsServer; now calls `Dispose()` instead of `Close()`/`Stop()`
- Fixed `TcpClient?.Close()` to `TcpClient?.Dispose()` in ClientConnection
- Removed resource disposal from `Disconnect()`/`Shutdown()` methods to prevent double-disposal; these methods now only manage connection state

## v0.1.10
- Added `AuthenticationHandler` property to `McpHttpServer` for optional async request authentication
- Added `AuthenticationResult` class with `IsAuthenticated`, `Principal`, `Claims`, `StatusCode`, and `ErrorMessage` properties
- Health check (`/`) and `ping` JSON-RPC method bypass authentication to allow connectivity validation without credentials
- CORS preflight (`OPTIONS`) requests bypass authentication
- When `AuthenticationHandler` is not set, behavior is unchanged from previous versions

## v0.1.x
- Initial release

## Previous Versions

Notes from previous versions will be pasted here.
