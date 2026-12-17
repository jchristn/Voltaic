# MCP and A2A hosting fixes: implementation plan

Status: complete. Phases 1 and 2 were released in v2.6.0, Phases 3 to 6 in v2.7.0, and Phase 7 ran for both. The
recommended answers to Q1 to Q5 were built; changing one is a default value. Written 2026-12-16 against `main` at `1a2f283` (package version 2.5.0).

This plan closes gaps in `Voltaic.Mcp` and `Voltaic.A2A` that any application hosting MCP tools or A2A agents can run
into. Some are defects against the A2A 1.0 specification. Others are places where the library makes a decision that
belongs to the host, with no way to change it. Every fix is for all Voltaic users. No API, default, name, example or
test may refer to one consuming application.

## How to use this document

- Phases run in order. Inside a phase, take items in order unless one says otherwise.
- Mark an item `[-]` when started, `[x]` when done, `[!]` when blocked, with the reason. An item is `[x]` only when its
  **Evidence** line names the tests that prove it and the commands that were run. Code that was not built and run is
  not done.
- If the code contradicts the plan, fix the plan text in the same change and add a row to the
  [Validation log](#validation-log).
- Member names below are proposals. A better name that fits the library is fine: record it. The behavior is what
  matters.
- Read `CLAUDE.md` first. It holds the coding rules, the build and test commands and the project layout.

## Summary

| # | Area | Today | After | Kind |
|---|---|---|---|---|
| 1 | MCP unknown tool | `tools/call` for a missing tool always answers `-32602 Tool 'x' was not found.` | The host may answer instead, on all four servers | New option |
| 2 | A2A hosting | One agent per `HttpListener`, at the port's root; dispatch is private; in-process calls lose the caller | A public endpoint class that runs in any HTTP server, with many agents and an explicit caller | New API |
| 3 | A2A task isolation | The task store never learns who is asking, so any caller can read, list and cancel any task | Every store call carries the caller; the in-memory store scopes tasks by principal | Spec defect (MUST) |
| 4 | A2A card signing | `AgentCardSignature` is a model only, and a card with a spec-shaped signature `header` cannot be read | Canonicalize, sign and verify, with no new dependency | Spec defect, new API |
| 5 | A2A push notifications | Configurations only in memory; no way to sign a delivery or see its outcome | A pluggable store, a request hook and an attempt event | New option |
| 6 | Outbound address policy | Internal to push delivery; other clients copy a recipe from the README | A public policy that every HTTP client can use | New API |
| 7 | A2A stream lifetime | A subscription stays open after its task ends; a failed HTTP+JSON stream never answers | Streams end at a terminal state; early errors get a real status | Spec defect (MUST) |
| 8 | A2A protocol version | `A2A-Version: 9.9` is served as 1.0 | `VersionNotSupportedError` on every binding | Spec defect (MUST) |
| 9 | A2A request hygiene | Retried `messageId` runs the agent twice; bodies have no limit; cards have no cache headers | Optional deduplication, a body limit, `ETag` and `Cache-Control` | Option, spec SHOULD |

## Evidence

"Seen" was confirmed on 2026-12-16 by a console program against a build of `1a2f283`. "Read" comes from the source.

| # | Observation | How |
|---|---|---|
| 1 | `McpEndpoint.CallToolCoreAsync` (`Mcp/McpEndpoint.Tools.cs:105`) throws before any host code runs. The check also comes before the rate limiter, so unknown names are not limited | Read |
| 2 | `A2ACallerContext` is internal, so `A2ARequestContext.Principal` is null when the public methods of `A2AHttpServer` are called in-process | Seen on 2.4.0, read here |
| 2 | `GET /acme/tasks` answers 404. `a2a.proto` 1.0.0 declares a `/{tenant}/...` form of every HTTP+JSON route | Seen |
| 3 | With an `AuthenticationHandler` set, principal `bob` lists both tasks created by principal `alice` | Seen |
| 4 | Reading a card whose signature has `"header":{"x":1}` throws `JsonException`, so the **whole card** is unreadable. The specification makes `header` an object | Seen |
| 4 | Voltaic writes an unset header as `"header":""`, which is not an object either | Seen |
| 5 | `_PushConfigs` is a private dictionary. `_PushTails` gains an entry per task and webhook and never loses one | Read |
| 6 | `A2AWebhookAddressPolicy` is internal. `IsPublic` returns true for NAT64 (`64:ff9b::/96`) and 6to4 (`2002::/16`) addresses that embed a private IPv4 address, and for IPv4-compatible `::a.b.c.d` | Read |
| 7 | A subscription received the `Completed` event at 0.5 s and was still open at 4 s, when the caller canceled it | Seen |
| 7 | `POST /tasks/{unknown}:subscribe` starts a 200 event stream, fails, and never closes: the client waited until its own timeout | Seen |
| 7 | `SubscribeToTaskAsync` reads the task, then registers for events. An event in between is lost, and if it was the last one the stream never ends | Read |
| 8 | `A2A-Version: 9.9`, a missing header and `?A2A-Version=9.9` are all served as 1.0. Nothing raises `A2AErrorCode.VersionNotSupported` | Seen |
| 9 | Sending the same `messageId` twice created two tasks | Seen |
| 9 | A 64 MiB body is read in full before it is rejected as bad JSON. The other transports stop at `MaxMessageSize` | Seen |
| 9 | The Agent Card is served with neither `Cache-Control` nor `ETag` | Seen |

## Specification basis

Quotes are from the tagged A2A 1.0.0 documents: `docs/specification.md` and `specification/a2a.proto` in
`github.com/a2aproject/A2A` at `v1.0.0`.

- **3.1.6:** "The stream MUST terminate when the task reaches a terminal state (`completed`, `failed`, `canceled`, or
  `rejected`)." Section 11.7 also describes streams closing at an interrupted state. This plan closes a subscription
  only at a terminal state, because 3.1.6 governs `SubscribeToTask` and a subscriber may want to see a task resume.
- **3.3.1:** a send operation may be idempotent, and agents may use `messageId` to detect duplicates. What to return for
  a duplicate is not specified.
- **3.3.2:** "Servers SHOULD NOT distinguish between 'does not exist' and 'not authorized'". Both are `TaskNotFoundError`.
- **3.5.2:** events are delivered in order, to every active stream of the task, and each stream gets the same events.
- **3.6:** only `Major.Minor` counts. An unsupported version gets `VersionNotSupportedError`. The version may arrive as
  an `A2A-Version` request parameter. An empty value means 0.3.
- **8.4:** RFC 8785 canonical JSON without `signatures`, default values removed by the presence rules of 5.7, signed as
  RFC 7515 JWS. `alg` and `kid` are required in the protected header; `typ` should be `JOSE`; `jku` is optional.
- **8.6:** cards should carry `Cache-Control` with `max-age`, and an `ETag`.
- **13.1:** implementations "MUST scope results to the caller's authorized access boundaries", for list, get, cancel,
  subscribe and push configuration.
- **13.4:** agents should limit message sizes.

MCP treats an unknown tool as a protocol error, so item 1 keeps today's answer unless the host asks for another.

## Rules for this work

1. **General first.** Each API is justified by a need a stranger would recognize. If an option makes sense for only one
   application, leave it out.
2. **Additive.** Existing code compiles unchanged and existing binaries keep loading. New interface members have default
   implementations (`IA2AAgentHandler.CancelAsync` already sets that precedent). The few behavior changes are listed in
   [Behavior changes](#behavior-changes) and nowhere else.
3. **Every transport.** An MCP change covers `McpServer`, `McpHttpServer`, `McpTcpServer` and `McpWebsocketsServer`, on
   every protocol revision. An A2A change covers JSON-RPC, HTTP+JSON and gRPC, or the plan says why not.
4. **Native AOT stays clean.** No reflection-based JSON. A new serialized type goes into `Core/VoltaicJsonContext.cs`,
   or the `Json.TypeInfo` suite fails. Trimming and AOT warnings are build errors.
5. **No new package dependencies.** Signing uses `System.Security.Cryptography`.
6. **Secrets stay out of output.** No credential, token, private key, signature or payload in logs, exception messages,
   spans or metric labels. Labels come from fixed sets: never a tool name a client invented, a task ID or a raw path.
7. **House style.** `CLAUDE.md` rules: explicit types, no tuples, one type per file, `using` inside the namespace, XML
   documentation with defaults, limits, thread safety and exceptions. No em-dashes.
8. **Joel's to decide.** Version numbers, tags, releases, package publishing, commits and pushes happen only when Joel
   asks. Write the changelog under `## Unreleased`.

## Decisions for Joel

Each has a recommendation. Work can start on it, because every one is a default value or a label that is cheap to flip.

| # | Question | Recommendation |
|---|---|---|
| Q1 | One release or two? | Two minors. First: Phases 1 and 2 (small, and they fix spec defects). Second: Phases 3 to 6. Phase 7 runs before each release for what it contains |
| Q2 | Should `InMemoryA2ATaskStore` scope tasks by principal by default? | Yes. A server with authentication on should not show one caller's tasks to another. Servers without authentication see no change. `ScopeToPrincipal = false` restores the old behavior for hosts whose principals share tasks |
| Q3 | Should a request with no `A2A-Version` be refused? | No. Read strictly, a missing version means 0.3, which would cut off clients that work today. Accept it as 1.0, document that as a deliberate relaxation, and offer `RequireVersionHeader` for strict hosts |
| Q4 | Should `messageId` deduplication be on by default? | No. The specification only permits it, and a client that reuses IDs today would see its second message ignored |
| Q5 | What is the default body limit? | 16 MiB, the same as `MaxMessageSize` on the stdio, TCP and HTTP MCP servers |

## Phase 1: MCP, let the host answer an unknown tool

**Who needs it.** Any server whose tool list changes: a tool renamed in a major release, a plugin unloaded, a feature
off for one customer. MCP clients cache tool lists and models repeat names from earlier in a conversation. "Not found"
gives the model nothing to act on; "use `search_v2` instead" does.

**Design.** Each server gets one property:

```csharp
/// Answers a tools/call for a name that is not registered. Null (the default), or a handler that returns null,
/// keeps the -32602 "was not found" error.
public Func<McpUnknownToolCall, CancellationToken, Task<McpToolCallResult?>>? UnknownToolHandler { get; set; }
```

`McpUnknownToolCall` is a class, so fields can be added later: `Name`, `Arguments` (`RpcParameters?`),
`ProtocolVersion` and `Caller` (the same context a tool handler gets; null without authentication).

- [x] **VF-1.1** Add `McpUnknownToolCall` and the property to `McpEndpoint`, and expose it on all four servers. Call it
  where the lookup fails. Null falls through to today's exact error code and text.
  **Evidence:** `Mcp.UnknownTool` (16 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0.
- [x] **VF-1.2** Send the result down the path a normal tool result takes: content downgrade for the session's revision,
  `resultType` stamping on `2026-07-28`, text validation. There is no output schema to check.
  **Evidence:** `Mcp.UnknownTool` (16 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. `Mcp.UnknownTool` runs on every revision and transport.
- [x] **VF-1.3** Rate limiting. When a handler is set, take a permit from the `tools` limiter before calling it and
  answer a refusal as for a known tool. With no handler nothing changes.
  **Evidence:** `Mcp.UnknownTool` (16 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0.
- [x] **VF-1.4** Failures. `McpProtocolException`, `McpToolException`, cancellation and other exceptions behave as they
  do from a registered tool, including `IncludeToolExceptionMessages`. A handler sees only names `tools/call` accepts.
  **Evidence:** `Mcp.UnknownTool` (16 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0.
- [x] **VF-1.5** Telemetry. Add the tool-call outcome `unknown_tool`, used with and without a handler. The client's name
  never becomes a label. Today such a call reports `protocol_error`: list the change in `UPGRADING.md`.
  **Evidence:** `Mcp.UnknownTool` (16 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. The telemetry suite expects `unknown_tool` with the tool label `_OTHER`.
- [x] **VF-1.6** Tests, new suite `Mcp.UnknownTool`: no handler keeps the old answer byte for byte; a handler returning
  null does the same; a handler's result arrives on stdio, TCP, WebSocket, Streamable HTTP and stateless HTTP, on every
  revision; the caller reaches it; rate limiting; each kind of exception; cancellation; a tool registered later wins;
  `tools/list` does not change.
  **Evidence:** `Mcp.UnknownTool` (16 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0.
- [x] **VF-1.7** Add a renamed-tool example to `Sample.McpServer` and a call through a handler to `Test.Aot`.
  **Evidence:** `Sample.McpServer` builds without warnings; `Test.Aot` 81 of 81 as native osx-arm64 binaries on both frameworks.

## Phase 2: A2A, conformance fixes that need no new hosting API

These are independent of Phase 3 and small enough to release on their own.

### Streams end (item 7)

- [x] **VF-2.1** Order events per task. Apply, save and notify for one task run under a per-task asynchronous gate, and
  a subscription takes its snapshot and registers under the same gate. No event is lost or delivered twice. The gate
  also stops a cancel and a running handler from overwriting each other's saved state. Never hold it while host handler
  code runs, and drop it when the task has no writer and no subscriber.
  **Evidence:** `A2A.Streams` (37 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. 22 of the first 25 cases failed before the fix.
- [x] **VF-2.2** Keep a terminal state terminal. Today a status event from a handler that is still running can move a
  canceled task back to working. Ignore later status and artifact events for a terminal task and log them.
  **Evidence:** `A2A.Streams` (37 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0.
- [x] **VF-2.3** End a subscription after it yields the event that carries a terminal state, whether as a status update
  or as a whole task. Other subscriptions to the same task each get that event first. Interrupted states do not end it.
  **Evidence:** `A2A.Streams` (37 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0.
- [x] **VF-2.4** Answer early errors properly on HTTP+JSON. Fetch the first stream item before sending headers, so an
  unknown task is a 404 with the usual error body. An error after the stream has started closes the connection. Check
  that `:subscribe` works with both `GET` (as in the proto) and `POST` (as Voltaic's client sends it).
  **Evidence:** `A2A.Streams` (37 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. Corrected: the wait for the first item is bounded to 5 seconds, then the headers are sent, so a silent agent does not look like a dead server.
- [x] **VF-2.5** Enforce the declared capability. 3.3.4 requires `UnsupportedOperationError` for streaming operations when
  the card does not declare `capabilities.streaming`. A card that never set the flag would stop streaming, so first
  measure how many samples and tests rely on it, then record the choice here: enforce only an explicit `false` (the
  recommendation) or also a missing value.
  **Evidence:** `A2A.Streams` (37 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. Choice: only an explicit `false` is enforced, as recommended.

### Protocol version (item 8)

- [x] **VF-2.6** Check the requested version on every operation, on all three bindings: the `A2A-Version` header, the
  request parameter of the same name, or the gRPC metadata key `a2a-version`. The header wins when both are present.
  Compare `Major.Minor`, so `1.0.3` is 1.0.
  **Evidence:** `A2A.Version` (13 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. 8 of the first 9 cases failed before the fix.
- [x] **VF-2.7** Refuse an unsupported or malformed version with `A2AErrorCode.VersionNotSupported`: `-32009` in JSON-RPC,
  HTTP 400 in HTTP+JSON, `FAILED_PRECONDITION` in gRPC. Name the supported versions in the message and the error data.
  Fetching the public card needs no version, or a client could never find out what is supported.
  **Evidence:** `A2A.Version` (13 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0.
- [x] **VF-2.8** Add `A2AProtocol.SupportedVersions` and `RequireVersionHeader` (default false, see Q3) on both servers.
  **Evidence:** `A2A.Version` (13 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0.
- [x] **VF-2.9** Expose the error to callers: `A2AClient`, `A2AHttpJsonClient` and `A2AGrpcClient` surface
  `VersionNotSupported` as the typed code, with the supported versions readable from its data.
  **Evidence:** `A2A.Version` (13 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. `A2AClient` also raises a plain JSON error that answers a streaming request, as the official Python SDK server sends.

### Request size and card caching (item 9, first part)

- [x] **VF-2.10** `MaxRequestBodySize` on `A2AHttpServer` and `A2AGrpcServer`, default per Q5, with a validated setter.
  Refuse a larger `Content-Length` without reading, and stop reading a chunked body at the limit. Answer HTTP 413, or
  `RESOURCE_EXHAUSTED` on gRPC, and count it under the existing `too_large` rejection reason. Look for an existing Watson
  limit first and document how the two relate.
  **Evidence:** `A2A.Limits` (10 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. Watson reads a whole request before the host sees it, so its own limit is set to twice `MaxRequestBodySize`; the README explains it.
- [x] **VF-2.11** Serve the public card with a strong `ETag` (a hash of the bytes sent) and `Cache-Control: public,
  max-age=N`, where N comes from `AgentCardMaxAge` (default five minutes; zero sends `no-cache`). Answer a matching
  `If-None-Match` with 304. The extended card depends on the caller, so it gets `private, no-store`. Cover the card
  endpoints of the gRPC server, and keep `Vary: Origin` correct with CORS on.
  **Evidence:** `A2A.Limits` (10 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0.
- [x] **VF-2.12** Release the per-webhook delivery chain (`_PushTails`) once it has drained.
  **Evidence:** `A2A.Limits` (10 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0.

### Signature header shape (item 4, first part)

- [x] **VF-2.13** Read `AgentCardSignature.Header` from a JSON object and write it as one. The property stays a `string`
  holding JSON text, as the gRPC mapping already treats it, through a converter. Leave it out when empty. Still read the
  string form that Voltaic 2.5.0 and earlier wrote.
  **Evidence:** `A2A.Limits` (10 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. The official Python SDK reads a Voltaic card with an object header, and the reverse.

### Tests

- [x] **VF-2.14** New suites `A2A.Streams`, `A2A.Version` and `A2A.Limits`, run over every binding that applies. Include:
  an event raced against a new subscription, many times; two subscribers to one task; cancel during a running handler;
  every terminal state; version values `1.0`, `1.0.3`, `0.3`, `9.9`, empty, missing and garbage; bodies one byte under
  and over the limit, with and without `Content-Length`; 304 handling; cards with object, string and absent headers.
  **Evidence:** `A2A.Streams` (37 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. `A2A.Version` (13 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. `A2A.Limits` (10 cases), console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0.

## Phase 3: A2A, an endpoint that runs anywhere (items 2, 3 and 9)

**Who needs it.** Anyone with an HTTP server already: ASP.NET Core, Watson, a serverless function, a test that wants no
socket. Also anyone serving more than one agent, or agents that belong to different customers.

**Design.** Move the task engine and the dispatch out of `A2AHttpServer` into a public class that does no networking.
`A2AHttpServer` and `A2AGrpcServer` become thin hosts over it, so there is one implementation.

| Type | Purpose |
|---|---|
| `A2AEndpoint` | Owns operations, event fan-out and push delivery. `HandleAsync(A2AEndpointRequest, CancellationToken)` serves the cards, JSON-RPC and HTTP+JSON. It also has the typed operations, each taking an `A2ACallContext` |
| `A2AEndpointRequest` | Method, path below the base path, query, headers, body stream, and the caller the host authenticated |
| `A2AEndpointResponse` | Status, headers, and either a body or an `IAsyncEnumerable` of ready-to-write event bytes. Disposing it ends the stream |
| `A2ACallContext` | `Caller` (`AuthenticationResult?`), `Tenant`, `AgentId`, `Binding`, `ProtocolVersion`, read-only request headers |
| `A2AAgent` | What one agent is: `Id`, card, handler, task store, push configuration store, and an optional extended card chosen per caller |
| `IA2AAgentResolver` | Returns the `A2AAgent` for a call context, or null for "not found". A single-agent implementation is built in |

Authentication, TLS, CORS and origin checks stay with the host. The listener classes keep doing theirs.

- [x] **VF-3.1** Write the public surface of the types above, with XML documentation and no bodies, and compile three
  callers against it before building the rest: the existing listener, an ASP.NET Core minimal-API handler and a Watson
  route. Change the shape here if one of them is awkward. ASP.NET Core may be used in a test or sample project only.
  **Evidence:** `A2A.Hosts` (48 cases). Three callers were compiled and run: the listener, ASP.NET Core (`Sample.A2AAspNetCore`) and Watson (the README example).
- [x] **VF-3.2** Move the engine into `A2AEndpoint`. All existing A2A suites pass unmodified before anything new is added.
  **Evidence:** the A2A suites of 2.6.0 pass on the moved engine, with one test made deterministic for Windows.
- [x] **VF-3.3** Rebuild `A2AHttpServer` and `A2AGrpcServer` on it. Their public members stay and behave as before. Both
  expose the `Endpoint`, so a process can serve several bindings with one set of tasks.
  **Evidence:** `A2A.Hosts` (48 cases), package validation against 2.5.0 and 2.6.0.
- [x] **VF-3.4** Carry the caller explicitly. The endpoint's operations take `A2ACallContext`. The older methods without
  one keep working. `A2ARequestContext` gains the call context, so handlers can read the tenant and headers.
  **Evidence:** `A2A.Hosts` (48 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-3.5** Serve many agents. Keys for tasks, subscriptions and deliveries include the agent's `Id`, so equal task
  IDs under two agents never meet. Resolution runs once per request. An unknown agent is a 404 that reveals nothing.
  **Evidence:** `A2A.Hosts` (48 cases), `A2A.Isolation` (21 cases). Agents are chosen by `AgentsPath` or by a resolver of the host.
- [x] **VF-3.6** Support tenants. Accept the `/{tenant}/...` form of every HTTP+JSON route, and the `tenant` field on
  JSON-RPC and gRPC. When path and body disagree, answer `InvalidParams`. Teach `A2AHttpJsonClient` to use the tenant
  path, which its documentation says is ignored today. `tenant` is routing information sent by the client and proves
  nothing about the caller: say so in the XML documentation and the README.
  **Evidence:** `A2A.Hosts` (48 cases), `A2A.Isolation` (21 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-3.7** Build card URLs from the host. Behind a proxy or a base path the endpoint cannot guess its public URL, so
  it serves what the `A2AAgent` supplies and never derives a URL from the `Host` header.
  **Evidence:** `A2A.Hosts` (48 cases). Cards are served as supplied.

### Task stores know the caller (item 3)

- [x] **VF-3.8** Give each `IA2ATaskStore` method an overload that takes `A2ACallContext`, with a default implementation
  that calls the existing method. Stores written for 2.5.0 compile and run unchanged. The engine calls only the new
  overloads, for reads, writes, cancel, subscribe and push configuration.
  **Evidence:** `A2A.Isolation` (21 cases), and an application compiled against 2.5.0 with its own `IA2ATaskStore` runs unchanged.
- [x] **VF-3.9** Let a store hide a task. Null from `GetTaskAsync` is `TaskNotFoundError` on every operation, with the same
  text whether the task is missing or belongs to someone else. Background saves after `returnImmediately` use the
  context of the request that started them.
  **Evidence:** `A2A.Isolation` (21 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-3.10** Scope `InMemoryA2ATaskStore` by agent, tenant and principal, with `ScopeToPrincipal` per Q2. The owner
  is recorded on the first save and kept beside the task, not inside `AgentTask`, so it never reaches the wire.
  **Evidence:** `A2A.Isolation` (21 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.

### Repeated messages (item 9, second part)

- [x] **VF-3.11** Add `DeduplicateMessages` (default per Q4) and a store method that claims a message ID atomically. It
  returns the task ID that owns the message, which is the caller's own on a first claim. The default implementation
  always grants the claim. Scope a claim like a task, so one caller cannot probe another's IDs.
  **Evidence:** `A2A.Deduplication` (16 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-3.12** Define a duplicate. A blocking send returns the existing task as it is now. A streaming send gets the
  task and then its remaining events. If the first send failed before it saved a task, its claim is released and a retry
  runs. If the agent answered with a message and no task, there is nothing to replay: return `InvalidParams` saying the
  message was already processed. Document each case.
  **Evidence:** `A2A.Deduplication` (16 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.

### Tests

- [x] **VF-3.13** Run one conformance matrix over four hosts: the HTTP listener, the gRPC server, the bare endpoint and an
  ASP.NET Core test host. Same cases, same results.
  **Evidence:** `A2A.Hosts` (48 cases), on `A2AHttpServer`, `A2AGrpcServer`, the bare endpoint and ASP.NET Core.
- [x] **VF-3.14** New suite `A2A.Isolation`: two principals, two tenants and two agents, across get, list, cancel,
  subscribe, continue, and push configuration create, get, list and delete, on every binding. Compare the bytes of
  "missing" and "not yours". Include a 2.5.0-style store with none of the new overloads.
  **Evidence:** `A2A.Isolation` (21 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-3.15** New suite `A2A.Deduplication`: concurrent duplicates, a duplicate after completion, after a failure, of a
  continuation, and of a streaming send.
  **Evidence:** `A2A.Deduplication` (16 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.

## Phase 4: A2A, sign and verify Agent Cards (item 4)

**Who needs it.** Anyone who publishes a card to a registry, caches cards, or must know that a card came from the party
it names.

**Design.** Canonicalization, signing, verification and key lookup are separate, so a host can keep keys in a file, a
certificate store, a hardware module or a cloud key service.

- [x] **VF-4.1** `JsonCanonicalizer` in `Voltaic.Core`: RFC 8785, with ECMAScript number formatting and UTF-16 key order.
  Reject duplicate keys, lone surrogates and numbers outside IEEE 754 double. Bound the depth.
  **Evidence:** `A2A.CardSigning` (20 cases), with the RFC 8785 vectors.
- [x] **VF-4.2** `A2ACardCanonicalizer`, from an `AgentCard` and from raw JSON. Drop `signatures`. Apply the 5.7 presence
  rules from a table built from `a2a.proto`: required fields always present, `optional` fields present when set, other
  defaults removed. Leave the free-form `params` of an extension alone. Keep fields the library does not know, because
  the signer may have covered them.
  **Evidence:** `A2A.CardSigning` (20 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-4.3** `A2ACardSigner`: ES256, ES384, ES512, RS256 and PS256 from `ECDsa` or `RSA`, plus a delegate that signs
  bytes for keys that cannot be exported. Write `alg`, `kid` and `typ`, and `jku` when given. Append a signature without
  disturbing the others, so two keys can overlap during a rotation. ECDSA signatures use the fixed-length `r || s` form.
  **Evidence:** `A2A.CardSigning` (20 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-4.4** `A2ACardVerifier`: takes allowed algorithms and an `IA2ACardKeyResolver` (`kid`, `jku`, `alg` to a key or
  none). It returns a result object naming the signature that passed and why the others failed. Refuse `none`, HMAC
  algorithms, an algorithm that does not fit the key, and unknown `crit` headers. Never accept a key from inside the
  card or its headers.
  **Evidence:** `A2A.CardSigning` (20 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-4.5** Key resolvers: a fixed trusted set, and an optional one that fetches a JWK Set from `jku`. Fetching is
  HTTPS only, limited to origins the host lists, uses an `HttpClient` the host supplies, and is bounded in size and time
  with a cache. Say clearly that a valid signature with a key from an attacker's own `jku` proves nothing.
  **Evidence:** `A2A.CardSigning` (20 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-4.6** A small JWK model that reads and writes public EC and RSA keys, so a host can publish its key set.
  Writing a private part must be impossible.
  **Evidence:** `A2A.CardSigning` (20 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-4.7** Let `A2ACardResolver` return the raw JSON with the parsed card, its `ETag` and its expiry, and take a
  previous result for a conditional request. Verification needs the bytes received, because parsing drops unknown
  fields. `GetAgentCardAsync` is unchanged.
  **Evidence:** `A2A.CardSigning` (20 cases). The method is `FetchAgentCardAsync`.
- [x] **VF-4.8** Tests, new suite `A2A.CardSigning`: the RFC 8785 test vectors; the canonicalization example in 8.4.1,
  byte for byte; every algorithm both ways; any changed field fails; key order and whitespace do not matter; unknown
  fields survive; two signatures with one valid; expired and unknown keys; algorithm confusion.
  **Evidence:** `A2A.CardSigning` (20 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-4.9** Check against the official Python SDK (1.1.5 or later), in both directions, with a card that has no empty
  values. That SDK also strips empty strings and lists from **required** fields and from extension `params`, which 8.4.1
  says to keep, so cards with such values will not verify across the two. Document the difference. Do not copy it. Keep
  generated fixtures in the test project, so the suite needs neither Python nor a network.
  **Evidence:** `A2A.CardSigning` (20 cases). A2A Python SDK 1.1.5 verified Voltaic cards signed with all five algorithms, and Voltaic verified a card the SDK signed with ES256 and RS256. The difference is in the README and `COMPATIBILITY.md`.

## Phase 5: Outbound address policy (item 6)

**Who needs it.** Any application that connects to a URL someone else supplied. The README shows about 25 lines of
`ConnectCallback` code to copy and leaves the hard part, `IsAllowed`, to the reader.

- [x] **VF-5.1** Public `OutboundAddressPolicy` in `Voltaic.Core`. The default allows public unicast addresses only.
  Options: allowed networks and blocked networks in CIDR form (reuse the parser behind `ProxyProtocolSettings`), and
  `RequireHttps`. Blocked wins over allowed. Methods: check a URI, check an address, create a handler.
  **Evidence:** `Security.AddressPolicy` (8 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-5.2** `CreateHandler()` returns a `SocketsHttpHandler` with redirects and proxies off that resolves, checks and
  connects to the same address. It works with `McpHttpClient`, `McpWebsocketsClient`, every A2A client and the card
  resolver. A refusal throws a typed exception that an application can tell from a network failure.
  **Evidence:** `Security.AddressPolicy` (8 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-5.3** Close the gaps. Unwrap IPv4 addresses embedded in NAT64, 6to4, Teredo and IPv4-compatible IPv6 before
  checking. Refuse documentation, benchmarking and other special-purpose ranges from the IANA registries. List every
  range in the XML documentation.
  **Evidence:** `Security.AddressPolicy` (8 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-5.4** Make push delivery use it, through a `PushNotificationAddressPolicy` property. `PushNotificationUrlValidator`
  keeps its meaning: when set, it alone decides. Delete `A2AWebhookAddressPolicy`.
  **Evidence:** `Security.AddressPolicy` (8 cases), `A2A.PushDelivery` (10 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-5.5** Tests, new suite `Security.AddressPolicy`: every range at both edges, mapped and embedded forms, a name
  that resolves to mixed addresses, a name that changes its answer, redirects, and each client through the handler.
  **Evidence:** `Security.AddressPolicy` (8 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.

## Phase 6: A2A push notifications a host can rely on (item 5)

**Who needs it.** Any agent whose tasks outlive a process restart, any receiver that wants to check a signature, and
any operator asked whether a webhook was delivered.

- [x] **VF-6.1** `IA2APushConfigStore`: save, get, list by task, delete, each with `A2ACallContext`. The in-memory version
  is the default and behaves as today. A failing store is logged and never fails the task. State in the XML
  documentation that stored entries contain webhook credentials and must be protected.
  **Evidence:** `A2A.PushDelivery` (10 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-6.2** Keep delivery order when the store is asynchronous: queue each event under the per-task gate of VF-2.1.
  **Evidence:** `A2A.PushDelivery` (10 cases), with a store whose reads take uneven times.
- [x] **VF-6.3** A request hook that runs before each attempt, after Voltaic has set its own headers. It receives the exact
  body bytes, a delivery ID that stays the same across retries, the attempt number and the configuration, and may add
  headers. That is enough for HMAC, JWS or HTTP Message Signatures. An exception fails that attempt only. Send the
  delivery ID as a header too, because receivers are told to expect duplicates.
  **Evidence:** `A2A.PushDelivery` (10 cases). The header is `X-A2A-Notification-Id`.
- [x] **VF-6.4** A `PushNotificationAttempted` event: delivery, task and configuration IDs, attempt, time taken, status or
  error kind, whether it will retry, and whether it was the last. No credentials or body. A handler that throws does not
  stop delivery.
  **Evidence:** `A2A.PushDelivery` (10 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-6.5** Expose the store, hook and event on `A2AHttpServer`, `A2AGrpcServer` and `A2AEndpoint`.
  **Evidence:** `A2A.PushDelivery` (10 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.
- [x] **VF-6.6** Tests, new suite `A2A.PushDelivery`: configurations survive a new server over the same store; order with a
  slow store; a signature computed in the hook verifies at the receiver; the delivery ID is stable across retries;
  attempt events for success, retry, failure and shutdown; callers cannot see each other's configurations.
  **Evidence:** `A2A.PushDelivery` (10 cases), `A2A.Isolation` (21 cases); console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0.

## Phase 7: Documentation, quality and release readiness

Run this before each release, for what that release contains. Update documents in the same change as the code; this
phase checks that nothing was missed.

- [x] **VF-7.1** `README.md`. New: answering an unknown tool; hosting A2A in your own web server, with complete ASP.NET
  Core and Watson examples; serving many agents and tenants; isolating callers' tasks, with a custom store; signing and
  verifying cards; push stores, signing and delivery outcomes. Changed: "A2A Endpoint Requirements", "Push
  notifications", "Security defaults" (body limit, webhook policy, task scoping), "Supplying the HTTP handler" (use the
  policy in place of the copied recipe), "Specification conformance", "When NOT to Use This", "API Surface", the
  contents list and the case counts. Every snippet compiles.
  **Note:** Phases 1 and 2 only. README covers the unknown-tool handler, task streams, versions, limits and caching.
  **Evidence:** v2.7.0: hosting in ASP.NET Core and Watson, agents and tenants, isolation, deduplication, card signing, push stores and hooks, the address policy. Every new snippet compiles, and the Watson one was run.
- [x] **VF-7.2** `CHANGELOG.md` under `## Unreleased`, in the shape of recent entries: a summary for someone deciding
  whether to upgrade, then Added, Changed, Fixed and Tests.
  **Note:** Phases 1 and 2 only. Released as v2.6.0.
  **Evidence:** v2.7.0 section.
- [x] **VF-7.3** `UPGRADING.md`: every row of [Behavior changes](#behavior-changes), who it affects and what to do.
  **Note:** Phases 1 and 2 only.
  **Evidence:** v2.7.0 section.
- [x] **VF-7.4** `COMPATIBILITY.md` covers only MCP today. Add an A2A 1.0 section: requirement, status per binding and the
  suite that proves it, including the relaxations from Q3 and VF-2.5. Add the unknown-tool option to the MCP notes.
  **Note:** Phases 1 and 2 only. Section 6 of `COMPATIBILITY.md`.
  **Evidence:** Section 6 extended for v2.7.0.
- [x] **VF-7.5** `TELEMETRY.md`: the `unknown_tool` outcome, the 413 rejection, refused versions, deduplicated messages,
  signature verification results and any new push labels. Check that route labels stay templates for tenant paths.
  **Note:** Phases 1 and 2 only.
  **Evidence:** Tenant and agent routes are templates, and a failed hook has the `error.type` `hook`. Deduplicated messages and signature verification have no metric: verification is a call the application makes and whose result it holds, and a repeat answers with the first task. A metric can be added when someone needs one.
- [x] **VF-7.6** `CLAUDE.md`: the new types, the rule that A2A behavior belongs in `A2AEndpoint`, and the corrected case
  count. `Test.Shared/API_COVERAGE.md`: a row for every new public type.
  **Note:** Phases 1 and 2 only.
  **Evidence:** both files updated.
- [x] **VF-7.7** Samples. `Sample.A2AServer` shows two agents, a signed card and a scoped store. A new small sample hosts an
  A2A agent in ASP.NET Core. `Test.A2AServer` and `Test.A2AClient` gain switches for the new behavior.
  **Note:** Phases 1 and 2 only. `Sample.McpServer` has a renamed-tool handler; `Test.A2AServer --require-version`.
  **Evidence:** `Sample.A2AAspNetCore` shows two agents, signed cards and per-caller tasks, so `Sample.A2AServer` stays the small single-agent example. The manual test applications got no new switches, because the suites cover the same ground.
- [x] **VF-7.8** Native AOT. Extend `Test.Aot` with the endpoint, signing and verification, the address policy handler and
  a custom push store. Publish and run it on net8.0 and net10.0 with no trimming or AOT warnings.
  **Note:** Phases 1 and 2 only. `Test.Aot` published for osx-arm64 and run on both frameworks, 81 of 81, no trimming or AOT warnings.
  **Evidence:** `Test.Aot` published for osx-arm64 and run on both frameworks, 87 of 87, no trimming or AOT warnings. It covers the endpoint, signing, verification and the address policy check. Push stores are interfaces without JSON or reflection, so they were left out.
- [x] **VF-7.9** API compatibility. Compare the public surface with the 2.5.0 package (the .NET SDK's package validation
  does this) and confirm that nothing was removed or changed. Then run an application compiled against 2.5.0, with its
  own `IA2ATaskStore`, against the new assembly without recompiling.
  **Note:** Phases 1 and 2 only. Package validation against 2.5.0 reports nothing on either framework. An application compiled against 2.5.0 with its own `IA2ATaskStore` runs against the new assembly.
  **Evidence:** package validation of 2.7.0 against 2.5.0 and 2.6.0 reports nothing. The application compiled against 2.5.0 runs on the 2.7.0 assembly.
- [x] **VF-7.10** Interoperability. Run the official A2A Python SDK as a client and as a server: send, stream, subscribe to
  the end, cancel, push, version refusal and a signed card. Run MCP Inspector against an unknown-tool handler. Record
  the versions used in `COMPATIBILITY.md`.
  **Note:** Phases 1 and 2 only. A2A Python SDK 1.1.5 as client (three bindings) and server (JSON-RPC, HTTP+JSON); card signatures were carried, not verified. MCP Inspector 2.19.0 refuses to call a tool the server does not list, so the MCP Python SDK 2.2.0 was used for the unknown-tool call.
  **Evidence:** rerun for 2.7.0: A2A Python SDK 1.1.5 as client (three bindings) and server, card signatures in both directions, MCP Python SDK 2.2.0.
- [x] **VF-7.11** Performance. A short before-and-after of send, stream and a subscription with 100 listeners, to catch an
  accident in the per-task gate. Report the numbers. They decide nothing on their own.
  **Note:** Phases 1 and 2 only. Three rounds, before and after: send 0.37 to 0.54 ms and 0.39 to 0.49 ms; a stream of 102 events 2.5 to 3.8 ms and 2.3 to 2.7 ms; 100 subscribers with 1,000 events 49 to 69 ms and 37 to 71 ms.
  **Evidence:** 2.5.0 and 2.7.0, three rounds each: send 1.5 to 1.9 ms and 0.8 to 2.3 ms; a stream of 102 events 3.6 to 4.9 ms and 2.5 to 3.9 ms; 100 subscribers with 1,000 events 12 to 37 ms and 11 to 28 ms, on a busy machine.
- [x] **VF-7.12** Full run: the solution builds without warnings; the console, xUnit and NUnit runners pass on net8.0 and
  net10.0; `Test.Aot` passes. Note which operating systems ran locally and which only CI covers.
  **Note:** Phases 1 and 2 only. console, xUnit and NUnit, 960 of 960 on net8.0 and net10.0. macOS ran locally; Linux and Windows run in CI.
  **Evidence:** console, xUnit and NUnit, 1089 of 1089 on net8.0 and net10.0; the solution builds without warnings. macOS ran locally; Linux and Windows run in CI.
- [x] **VF-7.13** Review the result as a stranger would: build a two-agent host from the README alone and write down what
  was unclear. Search the diff for the names of consuming applications.
  **Note:** Phases 1 and 2 only. README snippets compiled and run in a separate project. The two-agent host needs Phase 3.
  **Evidence:** the README hosting, agents and signing examples were compiled in a separate project, and the diff names no consuming application.
- [x] **VF-7.14** [JOEL] Choose the version. Then update the version, the package release notes and the version mentions in
  the README, `CLAUDE.md`, `COMPATIBILITY.md` and `UPGRADING.md`, and rename the `Unreleased` section. Joel also
  decides on the commit, tag and release, and whether this file moves to `archive/`.
  **Note:** Version 2.6.0 for Phases 1 and 2, on Joel's instruction. This file moved to `archive/`.
  **Evidence:** 2.7.0, on Joel's instruction.

## Behavior changes

Everything an existing application could notice without changing its code.

| Change | Who notices | Way back |
|---|---|---|
| A subscription ends when its task ends | Callers that waited for a timeout | None: the specification requires it |
| HTTP+JSON streams that fail at once answer with an error status instead of an open 200 | Clients that hung before | None: it is a defect |
| An unsupported `A2A-Version` is refused | Clients that sent a wrong version and got away with it | None: the specification requires it |
| Events after a terminal state are ignored | Handlers that keep writing after a cancel | None: a terminal task cannot change |
| `streaming: false` in the card disables streaming operations | Servers whose card contradicts their behavior | Correct the card |
| Bodies over the limit get 413 | Senders of files over 16 MiB inline | `MaxRequestBodySize` |
| Cards carry cache headers, so clients may reuse one for up to five minutes | Hosts that change a card at run time | `AgentCardMaxAge` |
| The in-memory store hides other principals' tasks | Servers with authentication whose callers share tasks | `ScopeToPrincipal = false` |
| Webhooks to NAT64, 6to4 and special-purpose ranges are refused | Deliveries to such addresses | Allowed networks, or the validator |
| An unset signature header is left out of the card JSON | Readers of the empty string | None: it was not valid |
| Unknown-tool calls report the outcome `unknown_tool` | Dashboards that count `protocol_error` | Update the query |
| A streaming send ends at a terminal state however it was reached, and carries every event of its task | Clients with two concurrent sends to one task | None: 3.5.2 requires the same events on every stream |
| A streaming client's disconnect no longer stops events being saved, or the handler on gRPC | gRPC agents that relied on it to stop work | `CancelTask` |
| `returnImmediately` handlers on gRPC keep running after the call returns | gRPC agents whose work was cut off | None: it was a defect |
| A handler that throws during a streaming send leaves the task failed | Readers of the old last state | None: it was a defect |
| `A2AGrpcServer.Log` also carries the endpoint's messages | Log readers | Filter the messages |
| `StartAsync` of the MCP and JSON-RPC servers throws when they cannot listen, or (HTTP, WebSocket) already run | Code that does not observe the task | None: it was a defect |
| Tasks are kept apart by tenant, and two different tenants in one request are refused | Clients that change the tenant between requests for a task | Send the same tenant |
| `A2AHttpJsonClient` puts a tenant in the path | Clients of servers without tenant routes | Leave `Tenant` null |
| `SecurityRequirement` is written as `{"list":[...]}` | Voltaic clients up to 2.6.0 | None: the proto defines it |
| A canceled A2A client stream throws `OperationCanceledException` at once | Code that expected a quiet end | Catch it |
| Unreadable A2A parameters are `InvalidParams`, not `InternalError` | Readers of the code | None: it was a defect |
| gRPC errors carry the exact A2A code | Code that expected `UnsupportedOperation` | None: it was a defect |
| `GET /tasks/{id}:cancel` is a 404 | Clients that canceled with `GET` | `POST` |
| Extended-card errors on the gRPC server's HTTP endpoint are HTTP+JSON errors | Readers of the plain text | None |
| Setting `AgentCard` to null throws | Code that did so | Set a card |

## Not in this plan

- OAuth flows, an authorization server, or any change to how hosts authenticate.
- Durable task or push stores for particular databases. The interfaces make them possible; they belong in other packages.
- Sharing live events between processes. A subscriber must be connected to the process that runs its task, as today.
  Document the limit.
- A delivery queue that survives a restart. The attempt event lets a host build one.
- A2A 0.3 support.
- Removing anything. Obsolete members wait for the next major version.

## Risks

| Risk | What to do |
|---|---|
| Moving the engine (VF-3.2) changes behavior by accident | Move first, with the old suites unmodified, and add features after |
| The per-task gate deadlocks or slows streaming | Never hold it across host code; test with slow subscribers and slow stores; use VF-7.11 |
| New overloads make existing calls ambiguous | Compile the 2.5.0 samples and tests unchanged, including calls that pass `default` |
| The endpoint's shape suits `HttpListener` and little else | VF-3.1 writes three real callers before the implementation |
| Canonical JSON differs in a rare number or string | RFC 8785 vectors and the SDK comparison, not hand-written expectations |
| Cryptography differs by operating system | CI already runs on Linux, Windows and macOS; keep every signing test in the shared suite |

## Validation log

| Date | Item | What was checked | Result |
|---|---|---|---|
| 2026-12-16 | All | Source at `1a2f283`, a console program against that build, and the tagged A2A 1.0.0 specification and proto | The observations under [Evidence](#evidence). No code was changed |
| 2026-12-16 | VF-2.4 | `GET /tasks/{id}:subscribe` | It was routed to `GetTask` and answered 404; now it subscribes |
| 2026-12-16 | VF-2.1 | Handler lifetime on gRPC and on disconnect | Two more defects, fixed with Joel's agreement: gRPC canceled `returnImmediately` handlers when the call returned, and a disconnect stopped events being saved |
| 2026-12-16 | VF-2.4 | Closing a started stream | On macOS and Linux `HttpListener.Abort` ends a chunked body cleanly, so a cut stream looks like an end without a terminal event. The README says so |
| 2026-12-16 | VF-7.10 | Official SDKs | A streaming request refused with a plain JSON-RPC error gave `A2AClient` an empty stream. Fixed, with a test |
| 2026-12-16 | VF-7.12 | Two intermittent test failures in full runs | Both in the tests: one read a framed reply only once, the other used a port another process held on `::1`. Fixed; all six runs then passed 960 of 960 |
| 2026-12-16 | Follow-up | `McpHttpServer.StartAsync` when the port is taken | It logged the error and completed normally, so the caller was not told. Fixed in v2.7.0 on all network servers, suite `Server.Start` (6 cases) |
| 2026-12-16 | VF-4.2 | `SecurityRequirement` on the wire | Voltaic wrote a bare array where the proto has a `StringList` message, so official SDKs could not read such a card. Fixed; the old form is still read |
| 2026-12-16 | VF-4.4 | A card signed by the Python SDK | Its header contains `"jku": null`. The verifier treats null members as absent |
| 2026-12-16 | VF-3.13 | Canceling an idle client stream | `A2AClient` and `A2AHttpJsonClient` waited for the next event before they noticed. Fixed |
| 2026-12-16 | VF-3.13 | gRPC errors | Codes that share a gRPC status could not be told apart. Every A2A error now carries an `ErrorInfo` |
