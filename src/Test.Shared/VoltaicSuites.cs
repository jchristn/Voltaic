namespace Test.Shared
{
    using Touchstone.Core;

    public static class VoltaicSuites
    {
        public static IReadOnlyList<TestSuiteDescriptor> All(HashSet<string>? tags = null)
        {
            List<TestSuiteDescriptor> suites = new List<TestSuiteDescriptor>
            {
                ModelApiSuites.JsonRpcModels(),
                ModelApiSuites.EventArgsAndSupportingModels(),
                ComprehensiveModelSuites.JsonRpcSerializationMatrix(),
                ComprehensiveModelSuites.McpModelSerializationMatrix(),
                McpProtocolModelSuites.ProtocolAndCapabilities(),
                McpProtocolModelSuites.ContentResourcesPromptsAndTools(),
                McpVersionSuites.VersionRegistryAndResolver(),
                McpVersionSuites.VersionModelsAndErrors(),
                McpVersionSuites.DiscoveryAndCaching(),
                McpStatelessTransportSuites.StatelessStreamableHttp(),
                McpStatelessClientSuites.StatelessClient(),
                McpVersionMatrixSuites.Version20241105(),
                McpVersionMatrixSuites.Version20250326(),
                McpVersionMatrixSuites.Version20250618(),
                McpVersionMatrixSuites.Version20251125(),
                McpVersionMatrixSuites.Version20260728(),
                ApiSurfaceCoverageSuites.PublicApiInventory(),
                McpServerApiSuites.PublicRegistrationApi(),
                McpDiagnosticToolSuites.ProtocolMethodsAndDiagnosticTools(),
                McpDiagnosticToolSuites.SchemaValidation(),
                PublicApiValidationSuites.ClientApiValidation(),
                PublicApiValidationSuites.ServerApiValidation(),
                McpHttpProtocolSuites.StreamableHttpCoreProtocol(),
                McpHttpAdvancedProtocolSuites.StreamableHttpMatrix(),
                McpHttpAdvancedProtocolSuites.RegistryProtocolMatrix(),
                McpHttpAdvancedProtocolSuites.HttpClientMatrix(),
                McpHttpAuthSuites.RequestHeaderMatrix(),
                McpHttpCallContextSuites.CallContextPropagation(),
                McpHandshakeNegotiationSuites.HandshakeNegotiation(),
                McpStatelessResultSuites.StatelessResults(),
                McpHttpAuthParitySuites.AuthParity(),
                McpHttpSessionSuites.SessionLifecycle(),
                HttpAccessSecuritySuites.Policies(),
                HttpAccessSecuritySuites.HttpServers(),
                McpWebsocketsSecuritySuites.WebSocketSecurity(),
                McpClientHandlerSuites.ClientHandlers(),
                MessageFramingStrictSuites.StrictFraming(),
                McpSpecConformanceSuites.Conformance(),
                MessageFramingSuites.Framing(),
                MessageFramingAdvancedSuites.EdgeCases(),
                ClientConnectionSuites.QueueAndLifecycle(),
                ClientConnectionAdvancedSuites.ComprehensiveQueueAndLifecycle(),
                JsonRpcTcpIntegrationSuites.TcpClientServerProtocol(),
                McpStdioIntegrationSuites.StdioMcpParity(),
                McpStreamTransportStatelessSuites.StatelessOnStreams(),
                McpClientServerRequestSuites.ServerRequests(),
                McpHttpSseResumabilitySuites.Resumability(),
                McpHeaderParameterSuites.HeaderParameters(),
                McpSchemaValidationSuites.SchemaValidation(),
                McpStreamConformanceSuites.StreamConformance(),
                McpFeatureConformanceSuites.Notifications(),
                McpFeatureConformanceSuites.Features(),
                McpHttpConformanceSuites.Server(),
                McpHttpConformanceSuites.Client(),
                McpSpecEdgeSuites.Streams(),
                McpSpecEdgeSuites.Http(),
                McpComplianceSuites.Schemas(),
                McpComplianceSuites.Streams(),
                McpComplianceSuites.Http(),
                McpStrictSuites.Schemas(),
                McpStrictSuites.Streams(),
                McpStrictSuites.Http(),
                McpRigorSuites.Schemas(),
                McpRigorSuites.Lifecycle(),
                McpRigorSuites.Http(),
                McpClosureSuites.Schemas(),
                McpClosureSuites.Streams(),
                McpClosureSuites.Http(),
                McpRegexSuites.Engine(),
                McpRegexModernSuites.Cases(),
                McpHardeningSuites.Clients(),
                McpHardeningSuites.Servers(),
                McpPolishSuites.Cases(),
                McpSettleSuites.Cases(),
                McpLimitSuites.Cases(),
                McpCloseoutSuites.Cases(),
                McpRevisionMatrixSuites.Cases(),
                McpUnknownToolSuites.Cases(),
                McpTransportParitySuites.TcpMcpParity(),
                McpTransportParitySuites.WebSocketMcpParity(),
                ProxyProtocolSuites.Cases(),
                A2AProtocolSuites.ProtocolAndTransports(),
                A2AProtocolSuites.Hardening(),
                A2ACompatibilitySuites.OfficialSdkOracle(),
                A2AStreamSuites.Cases(),
                A2AVersionSuites.Cases(),
                A2ALimitSuites.Cases(),
                A2AHostSuites.Cases(),
                A2AIsolationSuites.Cases(),
                A2ADeduplicationSuites.Cases(),
                A2ACardSigningSuites.Cases(),
                A2APushDeliverySuites.Cases(),
                AddressPolicySuites.Cases(),
                ServerStartSuites.Cases(),
                TelemetrySuites.Cases(),
                JsonTypeInfoSuites.Cases(),
            };

            if (tags == null || tags.Count == 0)
            {
                return suites;
            }

            return suites
                .Select(suite => new TestSuiteDescriptor(
                    suite.SuiteId,
                    suite.DisplayName,
                    suite.Cases
                        .Where(testCase => testCase.Tags.Any(tag => tags.Contains(tag)))
                        .ToList(),
                    suite.BeforeSuiteAsync,
                    suite.AfterSuiteAsync))
                .Where(suite => suite.Cases.Count > 0)
                .ToList();
        }
    }
}
