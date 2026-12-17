namespace Voltaic.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    internal sealed partial class McpEndpoint
    {
        private const int DefaultPageSize = 100;

        private readonly object _Lock = new object();
        private readonly List<ToolRegistration> _Tools = new List<ToolRegistration>();
        private readonly List<ResourceRegistration> _Resources = new List<ResourceRegistration>();
        private readonly List<ResourceTemplateRegistration> _ResourceTemplates = new List<ResourceTemplateRegistration>();
        private readonly List<PromptRegistration> _Prompts = new List<PromptRegistration>();
        private readonly List<CompletionRegistration> _CompletionProviders = new List<CompletionRegistration>();
        private static readonly Regex _ToolNamePattern = new Regex("^[A-Za-z0-9_.-]{1,128}\\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public string ProtocolVersion { get; set; } = McpProtocol.LatestProtocolVersion;

        public string MaximumHandshakeProtocolVersion { get; set; } = McpProtocol.NewestHandshakeProtocolVersion;

        public string ServerName { get; set; }

        public string ServerVersion { get; set; } = "1.0.0";

        public bool SupportsListChangedNotifications { get; set; } = true;

        public bool SupportsResourceSubscriptions { get; set; } = true;

        public bool SupportsLogging { get; set; } = true;

        public bool IncludeToolExceptionMessages { get; set; }

        public Func<McpUnknownToolCall, CancellationToken, Task<McpToolCallResult?>>? UnknownToolHandler { get; set; }

        public Action<string>? ErrorLog { get; set; }

        // Raised with "tools", "resources", or "prompts" when a registration changes the list clients see, so the
        // server can send notifications/{kind}/list_changed (MCP: servers that declare listChanged should).
        public Action<string>? ListChanged { get; set; }

        private void RaiseListChanged(string kind)
        {
            try
            {
                ListChanged?.Invoke(kind);
            }
            catch (Exception ex)
            {
                ErrorLog?.Invoke($"list_changed notification failed: {ex.Message}");
            }
        }

        public string? ServerInstructions { get; set; }

        public long? ListCacheTtlMs { get; set; }

        public string? ListCacheScope { get; set; }

        public bool AdvertiseTasksExtension { get; set; }

        public long? DiscoverCacheTtlMs { get; set; }

        public string? DiscoverCacheScope { get; set; }

        public int PageSize { get; set; } = DefaultPageSize;

        public int PingIntervalMs { get; set; } = 30000;

        public int ProgressIntervalMs { get; set; } = 20;

        public McpRateLimits RateLimits { get; } = new McpRateLimits();

        private readonly McpRateLimiter _RateLimiter = new McpRateLimiter();

        // The per-client limiter, shared with sessions for the log message limit.
        internal McpRateLimiter RateLimiter => _RateLimiter;

        // The client a request belongs to, for the rate limits.
        private static string RateLimitClient()
        {
            return McpRequestScope.Current?.Session.RateLimitKey ?? "local";
        }

        public int PingTimeoutMs { get; set; } = 10000;

        public int PingFailureThreshold { get; set; } = 1;

        public McpEndpoint(string serverName)
        {
            VoltaicInstruments.EnsureCreated();
            ServerName = serverName;
            Subscriptions = new McpSubscriptions(this);
        }

        // The subscriptions/listen streams of 2026-07-28 clients.
        internal McpSubscriptions Subscriptions { get; }

        public object Initialize(RpcParameters? args)
        {
            // The initialize request must carry protocolVersion, capabilities, and clientInfo (name and version).
            JsonElement root = ParseObjectParams(args, "initialize");
            if (!root.TryGetProperty("protocolVersion", out JsonElement requested) || requested.ValueKind != JsonValueKind.String || String.IsNullOrWhiteSpace(requested.GetString()))
            {
                throw McpProtocolException.InvalidParams("initialize requires a protocolVersion string.");
            }

            if (!root.TryGetProperty("capabilities", out JsonElement capabilities) || capabilities.ValueKind != JsonValueKind.Object)
            {
                throw McpProtocolException.InvalidParams("initialize requires a capabilities object.");
            }

            if (!root.TryGetProperty("clientInfo", out JsonElement clientInfo) || clientInfo.ValueKind != JsonValueKind.Object
                || !clientInfo.TryGetProperty("name", out JsonElement clientName) || clientName.ValueKind != JsonValueKind.String
                || !clientInfo.TryGetProperty("version", out JsonElement clientVersion) || clientVersion.ValueKind != JsonValueKind.String)
            {
                throw McpProtocolException.InvalidParams("initialize requires a clientInfo object with name and version strings.");
            }

            // The specification requires a server that does not support the requested version to answer with another
            // version it supports (the client disconnects if it cannot use it), so an unknown version, such as one newer
            // than this server knows, negotiates to the cap instead of failing.
            string requestedVersion = requested.GetString()!;
            string negotiated = McpProtocol.IsSupportedVersion(requestedVersion)
                ? McpProtocol.NegotiateHandshakeVersion(requestedVersion, MaximumHandshakeProtocolVersion)
                : MaximumHandshakeProtocolVersion;

            Dictionary<string, object?> result = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                { "protocolVersion", negotiated },
                { "capabilities", BuildCapabilities() },
                { "serverInfo", new McpImplementation { Name = ServerName, Version = ServerVersion } }
            };

            if (!String.IsNullOrEmpty(ServerInstructions)) result["instructions"] = ServerInstructions;
            return result;
        }

        public object Initialized(RpcParameters? args)
        {
            return new McpEmptyResult();
        }

        /// <summary>
        /// Returns the revisions this server supports: the handshake-era revisions up to the handshake cap, and every
        /// stateless-era revision.
        /// </summary>
        public IReadOnlyList<string> SupportedVersions()
        {
            McpProtocolVersionInfo? cap = McpProtocol.GetVersionInfo(MaximumHandshakeProtocolVersion);
            int capIndex = cap == null ? -1 : McpProtocol.SupportedVersions.ToList().IndexOf(cap);
            return McpProtocol.SupportedVersions
                .Where((info, index) => info.Era == McpProtocolEra.Stateless || index <= capIndex)
                .Select(info => info.Version)
                .ToList();
        }

        public McpDiscoverResult Discover(RpcParameters? args)
        {
            // server/discover describes the stateless (2026-07-28) surface, where change notifications are delivered
            // through subscriptions/listen.
            McpServerCapabilities capabilities = BuildCapabilities(includeChangeNotifications: true);

            McpDiscoverResult result = new McpDiscoverResult
            {
                SupportedVersions = SupportedVersions().ToList(),
                Capabilities = capabilities,
                Instructions = ServerInstructions,
                TtlMs = DiscoverCacheTtlMs,
                CacheScope = DiscoverCacheScope,
                Meta = new Dictionary<string, object?>
                {
                    {
                        McpProtocol.MetaServerInfoKey,
                        new McpImplementation { Name = ServerName, Version = ServerVersion }
                    }
                }
            };

            return result;
        }

        public McpEmptyResult Ping(RpcParameters? args)
        {
            return new McpEmptyResult();
        }

        public bool UnregisterTool(string name)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));

            bool removed;
            lock (_Lock)
            {
                removed = _Tools.RemoveAll(tool => StringComparer.Ordinal.Equals(tool.Definition.Name, name)) > 0;
            }

            if (removed) RaiseListChanged("tools");
            return removed;
        }

        public List<McpHeaderParameter>? GetToolHeaderParameters(string name)
        {
            ToolRegistration? tool;
            lock (_Lock)
            {
                tool = _Tools.FirstOrDefault(existing => StringComparer.Ordinal.Equals(existing.Definition.Name, name));
            }

            return tool == null ? null : McpHeaderParameters.Extract(tool.Definition.InputSchema);
        }

        public ToolDefinition RegisterTool(ToolDefinition definition, Func<RpcParameters?, CancellationToken, Task<object>> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            ValidateToolDefinition(definition);
            definition.InputSchema = NormalizeObjectSchema(definition.InputSchema!, definition.Name, "input");
            if (definition.OutputSchema != null) definition.OutputSchema = NormalizeObjectSchema(definition.OutputSchema, definition.Name, "output");

            lock (_Lock)
            {
                _Tools.RemoveAll(tool => StringComparer.Ordinal.Equals(tool.Definition.Name, definition.Name));
                _Tools.Add(new ToolRegistration(definition, handler));
            }

            RaiseListChanged("tools");
            return definition;
        }

        public McpResource RegisterResource(McpResource resource, Func<string, CancellationToken, Task<McpReadResourceResult>> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            ValidateResource(resource);

            lock (_Lock)
            {
                _Resources.RemoveAll(existing => StringComparer.Ordinal.Equals(existing.Resource.Uri, resource.Uri));
                _Resources.Add(new ResourceRegistration(resource, handler));
            }

            RaiseListChanged("resources");
            return resource;
        }

        public McpResourceTemplate RegisterResourceTemplate(
            McpResourceTemplate template,
            Func<string, IReadOnlyDictionary<string, string>, CancellationToken, Task<McpReadResourceResult>> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            ValidateResourceTemplate(template);

            lock (_Lock)
            {
                _ResourceTemplates.RemoveAll(existing => StringComparer.Ordinal.Equals(existing.Template.UriTemplate, template.UriTemplate));
                _ResourceTemplates.Add(new ResourceTemplateRegistration(template, new McpUriTemplate(template.UriTemplate), handler));
            }

            RaiseListChanged("resources");
            return template;
        }

        public McpPrompt RegisterPrompt(McpPrompt prompt, Func<RpcParameters?, CancellationToken, Task<McpGetPromptResult>> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            ValidatePrompt(prompt);

            lock (_Lock)
            {
                _Prompts.RemoveAll(existing => StringComparer.Ordinal.Equals(existing.Prompt.Name, prompt.Name));
                _Prompts.Add(new PromptRegistration(prompt, handler));
            }

            RaiseListChanged("prompts");
            return prompt;
        }

        public void RegisterCompletionProvider(
            string referenceType,
            string? referenceId,
            string? argumentName,
            Func<McpCompleteRequest, CancellationToken, Task<McpCompleteResult>> handler)
        {
            if (String.IsNullOrWhiteSpace(referenceType)) throw new ArgumentNullException(nameof(referenceType));
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            lock (_Lock)
            {
                _CompletionProviders.RemoveAll(existing =>
                    StringComparer.Ordinal.Equals(existing.ReferenceType, referenceType) &&
                    StringComparer.Ordinal.Equals(existing.ReferenceId, referenceId) &&
                    StringComparer.Ordinal.Equals(existing.ArgumentName, argumentName));
                _CompletionProviders.Add(new CompletionRegistration(referenceType, referenceId, argumentName, handler));
            }
        }

        public object SubscribeResource(RpcParameters? args)
        {
            string uri = GetRequiredUri(args, "resources/subscribe");
            if (!SupportsResourceSubscriptions) throw new McpProtocolException(-32601, "Method not found: resources/subscribe (resource subscriptions are not supported).");
            McpRequestScope.Current?.Session.Subscribe(uri);
            return new McpEmptyResult();
        }

        public object UnsubscribeResource(RpcParameters? args)
        {
            string uri = GetRequiredUri(args, "resources/unsubscribe");
            if (!SupportsResourceSubscriptions) throw new McpProtocolException(-32601, "Method not found: resources/unsubscribe (resource subscriptions are not supported).");
            McpRequestScope.Current?.Session.Unsubscribe(uri);
            return new McpEmptyResult();
        }

        public object SetLogLevel(RpcParameters? args)
        {
            if (!SupportsLogging) throw new McpProtocolException(-32601, "Method not found: logging/setLevel (logging is not supported).");

            McpLevelParams? parameters = ParseParams<McpLevelParams>(args);
            if (parameters == null || parameters.Level == null)
            {
                throw McpProtocolException.InvalidParams("logging/setLevel requires a level parameter.");
            }

            string level = parameters.Level;
            if (!IsValidLogLevel(level))
            {
                throw McpProtocolException.InvalidParams($"Invalid log level '{level}'.");
            }

            McpSessionState? session = McpRequestScope.Current?.Session;
            if (session != null) session.LogLevel = level;
            return new McpEmptyResult();
        }

        public object Cancelled(RpcParameters? args)
        {
            return new McpEmptyResult();
        }

        public void Clear()
        {
            lock (_Lock)
            {
                _Tools.Clear();
                _Resources.Clear();
                _ResourceTemplates.Clear();
                _Prompts.Clear();
                _CompletionProviders.Clear();
            }
        }

        private McpServerCapabilities BuildCapabilities(bool includeChangeNotifications = true)
        {
            // Every feature is declared whether or not anything is registered yet: a capability declared at initialize
            // cannot be added later, so tools, resources, or prompts registered afterwards would otherwise be
            // unreachable for that session. Empty lists are valid answers.
            McpServerCapabilities capabilities = new McpServerCapabilities
            {
                Tools = new McpListChangedCapability { ListChanged = includeChangeNotifications ? SupportsListChangedNotifications : null },
                Resources = new McpResourceCapability
                {
                    ListChanged = includeChangeNotifications ? SupportsListChangedNotifications : null,
                    Subscribe = includeChangeNotifications ? SupportsResourceSubscriptions : null
                },
                Prompts = new McpListChangedCapability { ListChanged = includeChangeNotifications ? SupportsListChangedNotifications : null },
                Completions = JsonEmptyObject.Instance,
                Logging = SupportsLogging ? JsonEmptyObject.Instance : null
            };

            if (AdvertiseTasksExtension)
            {
                capabilities.Extensions = new Dictionary<string, object>
                {
                    { McpProtocol.TasksExtensionId, JsonEmptyObject.Instance }
                };
            }

            return capabilities;
        }

        // Cursors are opaque to clients. Each encodes the position and key of the last item returned, so a page resumes
        // after that item even when earlier items were added or removed in between.
        private Page<T> PageItems<T>(List<T> items, string? cursor, Func<T, string> key)
        {
            int offset = 0;
            if (!String.IsNullOrEmpty(cursor))
            {
                string decoded;
                try
                {
                    decoded = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
                }
                catch (FormatException)
                {
                    throw McpProtocolException.InvalidParams($"Invalid cursor '{cursor}'.");
                }

                int separator = decoded.IndexOf(':');
                if (separator <= 0 || !Int32.TryParse(decoded.Substring(0, separator), out int position) || position < 0)
                {
                    throw McpProtocolException.InvalidParams($"Invalid cursor '{cursor}'.");
                }

                string lastKey = decoded.Substring(separator + 1);
                int found = items.FindIndex(item => StringComparer.Ordinal.Equals(key(item), lastKey));
                offset = found >= 0 ? found + 1 : Math.Min(position, items.Count);
            }

            int pageSize = Math.Max(1, PageSize);
            List<T> pageItems = items.Skip(offset).Take(pageSize).ToList();
            int nextOffset = offset + pageItems.Count;
            string? nextCursor = nextOffset < items.Count && pageItems.Count > 0
                ? Convert.ToBase64String(Encoding.UTF8.GetBytes(nextOffset.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + key(pageItems[pageItems.Count - 1])))
                : null;
            return new Page<T>(pageItems, nextCursor);
        }

        private static JsonElement ParseObjectParams(RpcParameters? args, string method)
        {
            if (args == null || !args.HasValue) throw McpProtocolException.InvalidParams($"{method} requires params.");
            using (JsonDocument document = JsonDocument.Parse(args.RawJson!, JsonLimits.Document))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw McpProtocolException.InvalidParams($"{method} params must be a JSON object.");
                return document.RootElement.Clone();
            }
        }

        private static string? GetCursor(RpcParameters? args)
        {
            McpCursorParams? parameters = ParseParams<McpCursorParams>(args);
            return parameters?.Cursor;
        }

        private static string GetRequiredUri(RpcParameters? args, string method)
        {
            McpUriParams? parameters = ParseParams<McpUriParams>(args);
            if (parameters == null || parameters.Uri == null)
            {
                throw McpProtocolException.InvalidParams($"{method} requires a uri parameter.");
            }

            if (String.IsNullOrWhiteSpace(parameters.Uri))
            {
                throw McpProtocolException.InvalidParams($"{method} uri must be a non-empty string.");
            }

            return parameters.Uri;
        }

        private static bool IsValidLogLevel(string? level)
        {
            return level == "debug" ||
                level == "info" ||
                level == "notice" ||
                level == "warning" ||
                level == "error" ||
                level == "critical" ||
                level == "alert" ||
                level == "emergency";
        }

        private sealed record ToolRegistration(ToolDefinition Definition, Func<RpcParameters?, CancellationToken, Task<object>> Handler);

        private sealed record ResourceRegistration(McpResource Resource, Func<string, CancellationToken, Task<McpReadResourceResult>> Handler);

        private sealed record ResourceTemplateRegistration(
            McpResourceTemplate Template,
            McpUriTemplate Pattern,
            Func<string, IReadOnlyDictionary<string, string>, CancellationToken, Task<McpReadResourceResult>> Handler);

        private sealed record PromptRegistration(McpPrompt Prompt, Func<RpcParameters?, CancellationToken, Task<McpGetPromptResult>> Handler);

        private sealed record CompletionRegistration(
            string ReferenceType,
            string? ReferenceId,
            string? ArgumentName,
            Func<McpCompleteRequest, CancellationToken, Task<McpCompleteResult>> Handler);

        private sealed record Page<T>(List<T> Items, string? NextCursor);
    }
}
