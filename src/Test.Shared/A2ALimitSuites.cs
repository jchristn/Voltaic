namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;
    using Voltaic.A2A;
    using Voltaic.Core;

    /// <summary>
    /// A2A request size limits, Agent Card caching, the shape of a card signature's header, and what a server keeps per
    /// push notification webhook.
    /// </summary>
    public static class A2ALimitSuites
    {
        private const int _Limit = 8192;

        /// <summary>
        /// Cases.
        /// </summary>
        public static TestSuiteDescriptor Cases()
        {
            const string suiteId = "A2A.Limits";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(suiteId, "BodyLimit-jsonrpc", "JSON-RPC serves a body one byte under the limit and at it, and answers one byte over with 413 and an Invalid Request error, with and without Content-Length", ct => HttpBodyAsync("jsonrpc", ct)),
                Case(suiteId, "BodyLimit-http+json", "HTTP+JSON serves a body one byte under the limit and at it, and answers one byte over with 413 and the usual error body, with and without Content-Length", ct => HttpBodyAsync("http+json", ct)),
                Case(suiteId, "BodyLimit-grpc", "gRPC serves a body at the limit and ends a larger one with RESOURCE_EXHAUSTED while the connection stays usable", GrpcBodyAsync),
                Case(suiteId, "SettingsAreValidated", "The new settings have the documented defaults and limits on both servers", SettingsAsync),
                Case(suiteId, "CardCaching-http", "The public card has an ETag, Cache-Control, and Vary, and a matching If-None-Match gets 304, on A2AHttpServer", ct => CardCachingAsync("http+json", ct)),
                Case(suiteId, "CardCaching-grpc", "The public card has an ETag and Cache-Control, and a matching If-None-Match gets 304, on A2AGrpcServer", ct => CardCachingAsync("grpc", ct)),
                Case(suiteId, "SignatureHeaderShape", "A signature header is read from an object, from the older string form, and when absent or null, and is written as an object or left out", SignatureHeaderAsync),
                Case(suiteId, "SignedCardTravels", "A card with a spec-shaped signature header reaches the client on every binding", SignedCardAsync),
                Case(suiteId, "RejectionsAreCounted", "Refused versions and oversized bodies are counted as rejected messages on every binding, with the fixed reasons unsupported_version and too_large", TelemetryAsync),
                Case(suiteId, "PushChainsAreReleased", "A webhook's delivery chain is forgotten once its deliveries are done, and they stay in order", PushTailsAsync)
            };
            return new TestSuiteDescriptor(suiteId, "A2A limits, card caching, and signature headers", cases);
        }

        private static ScriptedAgent Agent()
        {
            return new ScriptedAgent(async (context, queue, updater, token) => await updater.CompleteAsync(token: token).ConfigureAwait(false));
        }

        private static async Task HttpBodyAsync(string binding, CancellationToken ct)
        {
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, Agent(), ct, http: s => s.MaxRequestBodySize = _Limit).ConfigureAwait(false);
            foreach (bool chunked in new[] { false, true })
            {
                foreach (int size in new[] { _Limit - 1, _Limit, _Limit + 1 })
                {
                    string message = "{\"message\":{\"role\":\"ROLE_USER\",\"messageId\":\"m\",\"parts\":[{\"text\":\"PAD\"}]}}";
                    string template = binding == "jsonrpc" ? "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"SendMessage\",\"params\":" + message + "}" : message;
                    string body = template.Replace("PAD", new string('a', size - template.Length + 3), StringComparison.Ordinal);
                    TestAssert.Equal(size, Encoding.UTF8.GetByteCount(body));

                    using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, fixture.BaseUrl + (binding == "jsonrpc" ? "/a2a" : "/message:send"))
                    {
                        Content = new StringContent(body, Encoding.UTF8, "application/json")
                    };
                    if (chunked)
                    {
                        request.Headers.TransferEncodingChunked = true;
                    }

                    using HttpResponseMessage response = await fixture.Http.SendAsync(request, ct).ConfigureAwait(false);
                    string answer = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    string where = $"{size} bytes, chunked {chunked}: {(int)response.StatusCode} {answer}";
                    if (size <= _Limit)
                    {
                        TestAssert.Equal(HttpStatusCode.OK, response.StatusCode, where);
                        TestAssert.True(answer.Contains("TASK_STATE_COMPLETED", StringComparison.Ordinal), where);
                        continue;
                    }

                    TestAssert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode, where);
                    JsonProbe error = TestJson.ParseRoot(answer).Get("error");
                    TestAssert.Equal(binding == "jsonrpc" ? -32600 : 413, error.Get("code").Int(), where);
                    TestAssert.True((error.Get("message").String() ?? String.Empty).Contains(_Limit.ToString(), StringComparison.Ordinal), where);
                }
            }

            A2AProtocolException typed = await A2AVersionSuites.FailureAsync(() => fixture.SendAsync(A2ABindingFixture.Request(new string('a', _Limit)), ct)).ConfigureAwait(false);
            TestAssert.Equal(A2AErrorCode.InvalidRequest, typed.ErrorCode, "The client raises the typed error.");
        }

        private static async Task GrpcBodyAsync(CancellationToken ct)
        {
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync("grpc", Agent(), ct, grpc: s => s.MaxRequestBodySize = _Limit).ConfigureAwait(false);
            TestAssert.Equal(TaskState.Completed, (await fixture.SendAsync(A2ABindingFixture.Request(new string('a', _Limit - 200)), ct).ConfigureAwait(false)).Task!.Status.State);
            A2AProtocolException error = await A2AVersionSuites.FailureAsync(() => fixture.SendAsync(A2ABindingFixture.Request(new string('a', _Limit)), ct)).ConfigureAwait(false);
            TestAssert.True(error.Message.Contains(_Limit.ToString(), StringComparison.Ordinal), "The message names the limit: " + error.Message);
            TestAssert.Equal(TaskState.Completed, (await fixture.SendAsync(A2ABindingFixture.Request("small"), ct).ConfigureAwait(false)).Task!.Status.State, "Later calls work.");

            using HttpRequestMessage raw = new HttpRequestMessage(HttpMethod.Post, fixture.BaseUrl + "/lf.a2a.v1.A2AService/SendMessage")
            {
                Version = HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact,
                Content = new ByteArrayContent(new byte[_Limit + 1])
            };
            using HttpResponseMessage response = await fixture.Http.SendAsync(raw, ct).ConfigureAwait(false);
            await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            string? status = response.TrailingHeaders.TryGetValues("grpc-status", out IEnumerable<string>? trailers) ? trailers.First()
                : response.Headers.TryGetValues("grpc-status", out IEnumerable<string>? headers) ? headers.First() : null;
            TestAssert.Equal("8", status, "One byte over is RESOURCE_EXHAUSTED.");
        }

        private static Task SettingsAsync(CancellationToken ct)
        {
            AgentCard card = A2ABindingFixture.CreateCard("http://localhost");
            using A2AHttpServer http = new A2AHttpServer("localhost", TestPorts.GetFreePort(), card);
            using A2AGrpcServer grpc = new A2AGrpcServer("localhost", TestPorts.GetFreePort(), card);
            TestAssert.Equal(16 * 1024 * 1024, http.MaxRequestBodySize);
            TestAssert.Equal(16 * 1024 * 1024, grpc.MaxRequestBodySize);
            TestAssert.Equal(TimeSpan.FromMinutes(5), http.AgentCardMaxAge);
            TestAssert.Equal(TimeSpan.FromMinutes(5), grpc.AgentCardMaxAge);
            TestAssert.False(http.RequireVersionHeader || grpc.RequireVersionHeader, "A version is optional by default.");
            TestAssert.Throws<ArgumentOutOfRangeException>(() => http.MaxRequestBodySize = 4095, "An invalid value is refused.");
            TestAssert.Throws<ArgumentOutOfRangeException>(() => grpc.MaxRequestBodySize = 4095, "An invalid value is refused.");
            TestAssert.Throws<ArgumentOutOfRangeException>(() => http.AgentCardMaxAge = TimeSpan.FromSeconds(-1), "An invalid value is refused.");
            TestAssert.Throws<ArgumentOutOfRangeException>(() => grpc.AgentCardMaxAge = TimeSpan.FromDays(366), "An invalid value is refused.");
            http.MaxRequestBodySize = 4096;
            http.AgentCardMaxAge = TimeSpan.Zero;
            TestAssert.Equal(4096, http.MaxRequestBodySize);
            TestAssert.Equal(TimeSpan.Zero, http.AgentCardMaxAge);
            return Task.CompletedTask;
        }

        private static async Task CardCachingAsync(string binding, CancellationToken ct)
        {
            await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, Agent(), ct).ConfigureAwait(false);
            string url = fixture.BaseUrl + A2AProtocol.AgentCardPath;
            string etag;
            using (HttpResponseMessage first = await fixture.Http.GetAsync(url, ct).ConfigureAwait(false))
            {
                TestAssert.Equal(HttpStatusCode.OK, first.StatusCode);
                etag = first.Headers.ETag?.Tag ?? String.Empty;
                TestAssert.True(etag.Length > 10 && first.Headers.ETag?.IsWeak == false, "The card has a strong ETag.");
                TestAssert.Equal("public, max-age=300", first.Headers.CacheControl?.ToString());
                byte[] bytes = await first.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                TestAssert.Equal("\"" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant() + "\"", etag, "The tag is the hash of the bytes.");
                if (binding != "grpc") TestAssert.Equal("Origin", String.Join(",", first.Headers.Vary), "A card without an Origin still varies by it.");
            }

            foreach (string match in new[] { etag, "W/" + etag, "\"other\", " + etag, "*" })
            {
                using HttpResponseMessage same = await GetAsync(fixture, url, match, null, ct).ConfigureAwait(false);
                TestAssert.Equal(HttpStatusCode.NotModified, same.StatusCode, "If-None-Match: " + match);
                TestAssert.Equal(0, (await same.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, "A 304 has no body.");
                TestAssert.Equal(etag, same.Headers.ETag?.Tag, "A 304 repeats the tag.");
            }

            using (HttpResponseMessage other = await GetAsync(fixture, url, "\"other\"", null, ct).ConfigureAwait(false)) TestAssert.Equal(HttpStatusCode.OK, other.StatusCode);

            if (binding != "grpc")
            {
                using HttpResponseMessage cors = await GetAsync(fixture, url, etag, "http://localhost:3000", ct).ConfigureAwait(false);
                TestAssert.Equal(HttpStatusCode.NotModified, cors.StatusCode);
                TestAssert.Equal("http://localhost:3000", cors.Headers.GetValues("Access-Control-Allow-Origin").First());
                TestAssert.Equal("Origin", String.Join(",", cors.Headers.Vary));
            }

            // A changed card has a new tag; zero makes clients ask every time.
            if (fixture.HttpServer != null)
            {
                fixture.HttpServer.AgentCard.Description = "changed";
                fixture.HttpServer.AgentCardMaxAge = TimeSpan.Zero;
                fixture.HttpServer.ExtendedAgentCard = A2ABindingFixture.CreateCard(fixture.BaseUrl);
            }
            else
            {
                fixture.GrpcServer!.AgentCard.Description = "changed";
                fixture.GrpcServer.AgentCardMaxAge = TimeSpan.Zero;
                fixture.GrpcServer.ExtendedAgentCard = A2ABindingFixture.CreateCard(fixture.BaseUrl);
            }

            using (HttpResponseMessage changed = await GetAsync(fixture, url, etag, null, ct).ConfigureAwait(false))
            {
                TestAssert.Equal(HttpStatusCode.OK, changed.StatusCode, "The old tag no longer matches.");
                TestAssert.Equal("no-cache", changed.Headers.CacheControl?.ToString());
            }

            using (HttpResponseMessage extended = await GetAsync(fixture, fixture.BaseUrl + A2AProtocol.ExtendedAgentCardPath, null, null, ct).ConfigureAwait(false))
            {
                TestAssert.Equal(HttpStatusCode.OK, extended.StatusCode);
                TestAssert.True(extended.Headers.CacheControl?.NoStore == true && extended.Headers.CacheControl.Private, "The extended card is never stored.");
                TestAssert.True(extended.Headers.ETag == null, "The extended card has no tag.");
            }

            using A2ACardResolver resolver = new A2ACardResolver();
            TestAssert.Equal("changed", (await resolver.GetAgentCardAsync(fixture.BaseUrl, ct).ConfigureAwait(false)).Description);
        }

        private static Task SignatureHeaderAsync(CancellationToken ct)
        {
            const string rest = "\"protected\":\"cA\",\"signature\":\"cw\"}";
            AgentCardSignature fromObject = Read("{\"header\":{\"kid\":\"k1\",\"nested\":{\"a\":[1,2]}}," + rest);
            TestAssert.Equal("k1", TestJson.ParseRoot(fromObject.Header).Get("kid").String());
            TestAssert.Equal("cA", fromObject.Protected);
            TestAssert.Equal("cw", fromObject.Signature);
            TestAssert.Equal("{\"kid\":\"k1\"}", Read("{\"header\":\"{\\\"kid\\\":\\\"k1\\\"}\"," + rest).Header, "The string form older versions wrote is still read.");
            TestAssert.Equal(String.Empty, Read("{\"header\":\"\"," + rest).Header);
            TestAssert.Equal(String.Empty, Read("{\"header\":null," + rest).Header);
            TestAssert.Equal(String.Empty, Read("{" + rest).Header);
            TestAssert.Throws<JsonException>(() => Read("{\"header\":5," + rest), "An invalid value is refused.");

            JsonProbe written = TestJson.ParseRoot(Write(fromObject));
            TestAssert.Equal(2, written.Get("header").Get("nested").Get("a")[1].Int(), "The header is written as an object.");
            TestAssert.Equal("cA", written.Get("protected").String());
            foreach (string text in new[] { "", "  ", "not json", "[1]", "\"text\"" })
            {
                string json = Write(new AgentCardSignature { Protected = "cA", Signature = "cw", Header = text });
                TestAssert.False(json.Contains("header", StringComparison.OrdinalIgnoreCase), $"'{text}' is left out: {json}");
            }

            return Task.CompletedTask;
        }

        private static async Task SignedCardAsync(CancellationToken ct)
        {
            foreach (string binding in A2ABindingFixture.Bindings)
            {
                await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, Agent(), ct, card => card.Signatures = new List<AgentCardSignature>
                {
                    new AgentCardSignature { Protected = "cA", Signature = "cw", Header = "{\"kid\":\"k1\"}" }
                }).ConfigureAwait(false);
                if (fixture.HttpServer != null) fixture.HttpServer.ExtendedAgentCard = fixture.HttpServer.AgentCard;
                if (fixture.GrpcServer != null) fixture.GrpcServer.ExtendedAgentCard = fixture.GrpcServer.AgentCard;

                using A2ACardResolver resolver = new A2ACardResolver();
                foreach (AgentCard card in new[] { await resolver.GetAgentCardAsync(fixture.BaseUrl, ct).ConfigureAwait(false), await fixture.GetExtendedCardAsync(ct).ConfigureAwait(false) })
                {
                    TestAssert.Equal("k1", TestJson.ParseRoot(card.Signatures![0].Header).Get("kid").String(), binding);
                    TestAssert.Equal("cA", card.Signatures[0].Protected, binding);
                }
            }
        }

        private static async Task TelemetryAsync(CancellationToken ct)
        {
            using TelemetryCapture capture = new TelemetryCapture();
            foreach (string binding in A2ABindingFixture.Bindings)
            {
                HeaderOverrideHandler transport = new HeaderOverrideHandler(A2AProtocol.VersionHeader, "9.9");
                await using A2ABindingFixture fixture = await A2ABindingFixture.StartAsync(binding, Agent(), ct, http: s => s.MaxRequestBodySize = _Limit, grpc: s => s.MaxRequestBodySize = _Limit, transport: transport).ConfigureAwait(false);
                await A2AVersionSuites.FailureAsync(() => fixture.ListAsync(ct)).ConfigureAwait(false);
                transport.Value = "1.0";
                await A2AVersionSuites.FailureAsync(() => fixture.SendAsync(A2ABindingFixture.Request(new string('a', _Limit)), ct)).ConfigureAwait(false);
                string label = binding == "jsonrpc" ? VoltaicTelemetryNames.TransportA2AJsonRpc : binding == "grpc" ? VoltaicTelemetryNames.TransportA2AGrpc : VoltaicTelemetryNames.TransportA2AHttpJson;
                foreach (string reason in new[] { "unsupported_version", "too_large" })
                {
                    TestAssert.True(
                        capture.Find(VoltaicTelemetryNames.RpcServerRejectedMessages, VoltaicTelemetryNames.AttrTransport, label, VoltaicTelemetryNames.AttrReason, reason).Count > 0,
                        $"{reason} is counted over {binding}.");
                }
            }
        }

        private static async Task PushTailsAsync(CancellationToken ct)
        {
            using HttpListener webhook = new HttpListener();
            int port = TestPorts.GetFreePort();
            webhook.Prefixes.Add($"http://127.0.0.1:{port}/");
            webhook.Start();
            List<string> received = new List<string>();
            Task receiver = Task.Run(async () =>
            {
                for (int i = 0; i < 4; i++)
                {
                    HttpListenerContext context = await webhook.GetContextAsync().ConfigureAwait(false);
                    using System.IO.StreamReader reader = new System.IO.StreamReader(context.Request.InputStream);
                    string body = await reader.ReadToEndAsync().ConfigureAwait(false);
                    lock (received) received.Add(body.Contains("artifact-0", StringComparison.Ordinal) ? "a0" : body.Contains("artifact-1", StringComparison.Ordinal) ? "a1" : body.Contains("WORKING", StringComparison.Ordinal) ? "working" : "completed");
                    context.Response.Close();
                }
            }, ct);

            ScriptedAgent agent = new ScriptedAgent(async (context, queue, updater, token) =>
            {
                await updater.StartAsync(token: token).ConfigureAwait(false);
                for (int i = 0; i < 2; i++) await updater.AddArtifactAsync(new Artifact { ArtifactId = "artifact-" + i, Parts = new List<Part> { Part.FromText("x") } }, token: token).ConfigureAwait(false);
                await updater.CompleteAsync(token: token).ConfigureAwait(false);
            });
            using A2AHttpServer server = new A2AHttpServer("localhost", TestPorts.GetFreePort(), A2ABindingFixture.CreateCard("http://localhost"), agent) { PushNotificationUrlValidator = _ => true };
            SendMessageRequest request = A2ABindingFixture.Request("go");
            request.Configuration = new SendMessageConfiguration { PushNotificationConfig = new PushNotificationConfig { Url = $"http://127.0.0.1:{port}/hook" } };
            await server.SendMessageAsync(request, false, ct).ConfigureAwait(false);
            await receiver.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            TestAssert.Equal("working,a0,a1,completed", String.Join(",", received));

            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (A2AStreamSuites.CountOf(server.Endpoint, "_PushTails", "Count") > 0 && DateTime.UtcNow < deadline) await Task.Delay(10, ct).ConfigureAwait(false);
            TestAssert.Equal(0, A2AStreamSuites.CountOf(server.Endpoint, "_PushTails", "Count"), "Nothing is kept for a webhook with no pending delivery.");
        }

        private static async Task<HttpResponseMessage> GetAsync(A2ABindingFixture fixture, string url, string? ifNoneMatch, string? origin, CancellationToken ct)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
            if (ifNoneMatch != null) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
            if (origin != null) request.Headers.TryAddWithoutValidation("Origin", origin);
            return await fixture.Http.SendAsync(request, ct).ConfigureAwait(false);
        }

        private static AgentCardSignature Read(string json)
        {
            return JsonSerializer.Deserialize<AgentCardSignature>(json, A2AJson.DefaultOptions)!;
        }

        private static string Write(AgentCardSignature signature)
        {
            return JsonSerializer.Serialize(signature, A2AJson.DefaultOptions);
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "a2a", "a2a-limits" });
        }
    }
}
