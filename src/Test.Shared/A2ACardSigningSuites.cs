namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;
    using Voltaic.A2A;
    using Voltaic.Core;

    /// <summary>
    /// Agent Card signatures: canonical JSON (RFC 8785), the card's canonical form, signing, verification, and key lookup.
    /// </summary>
    public static class A2ACardSigningSuites
    {
        private const string _SpecificationCard = "{\"name\":\"Example Agent\",\"description\":\"An example agent that echoes messages.\",\"version\":\"1.0.0\",\"supportedInterfaces\":[{\"url\":\"https://example.com/a2a/v1\",\"protocolBinding\":\"JSONRPC\",\"protocolVersion\":\"1.0\"}],\"capabilities\":{\"streaming\":false,\"pushNotifications\":false,\"extensions\":[]},\"defaultInputModes\":[\"text/plain\"],\"defaultOutputModes\":[\"text/plain\"],\"skills\":[{\"id\":\"echo\",\"name\":\"Echo\",\"description\":\"Echoes the input.\",\"tags\":[\"echo\"]}]}";

        private const string _SpecificationCanonical = "{\"capabilities\":{\"pushNotifications\":false,\"streaming\":false},\"defaultInputModes\":[\"text/plain\"],\"defaultOutputModes\":[\"text/plain\"],\"description\":\"An example agent that echoes messages.\",\"name\":\"Example Agent\",\"skills\":[{\"description\":\"Echoes the input.\",\"id\":\"echo\",\"name\":\"Echo\",\"tags\":[\"echo\"]}],\"supportedInterfaces\":[{\"protocolBinding\":\"JSONRPC\",\"protocolVersion\":\"1.0\",\"url\":\"https://example.com/a2a/v1\"}],\"version\":\"1.0.0\"}";

        /// <summary>
        /// Cases.
        /// </summary>
        public static TestSuiteDescriptor Cases()
        {
            const string suiteId = "A2A.CardSigning";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(suiteId, "Jcs.Vectors", "The RFC 8785 examples for structure, sorting, and strings have their canonical bytes", JcsVectorsAsync),
                Case(suiteId, "Jcs.Numbers", "Numbers are written as ECMAScript writes them, with the RFC 8785 samples", JcsNumbersAsync),
                Case(suiteId, "Jcs.Refusals", "Repeated names, lone surrogates, out-of-range numbers, and deep nesting are refused", JcsRefusalsAsync),
                Case(suiteId, "Canonical.Specification", "The example of section 8.4.1 has the specification's canonical form", SpecificationAsync),
                Case(suiteId, "Canonical.Presence", "Required fields are added, set optional fields are kept, and other defaults are dropped", PresenceAsync),
                Case(suiteId, "Canonical.Unknown", "Unknown fields and extension parameters are kept as they are", UnknownFieldsAsync),
                Case(suiteId, "Canonical.ModelAndWire", "A card has the same canonical form as an object and as the JSON a server sends", ModelAndWireAsync),
                Case(suiteId, "SecurityRequirements", "Scopes are written as the specification's list object, and the earlier array is still read", SecurityRequirementsAsync),
                Case(suiteId, "Sign.Algorithms", "A signature of each algorithm verifies, and fails after any change or with another key", AlgorithmsAsync),
                Case(suiteId, "Sign.Rules", "Signers refuse weak or unfitting keys and URLs that are not https", SignerRulesAsync),
                Case(suiteId, "Sign.Delegate", "A signing function gets the JWS signing input, and its signature verifies", DelegateAsync),
                Case(suiteId, "Verify.Rotation", "Two signatures are independent: one trusted key is enough", RotationAsync),
                Case(suiteId, "Verify.Attacks", "none, shared secrets, confused keys, crit, repeated members, and malformed text are refused", AttacksAsync),
                Case(suiteId, "Verify.Bounds", "At most sixteen signatures are checked", BoundsAsync),
                Case(suiteId, "Verify.Keys", "Expired, revoked, and wrongly used keys are refused", KeyRulesAsync),
                Case(suiteId, "Verify.ExternalFixture", "A card signed by the official Python SDK verifies", ExternalFixtureAsync),
                Case(suiteId, "Jwks.Json", "A key set round-trips, never carries private parts, and skips kinds it does not know", KeySetAsync),
                Case(suiteId, "Jwks.Resolver", "Key sets come only from listed https origins, are cached, and are fetched again for a new key", JwksResolverAsync),
                Case(suiteId, "Jwks.Failures", "A large, redirected, or failing key set fails the signature and is not asked for again at once", JwksFailuresAsync),
                Case(suiteId, "Fetch", "FetchAgentCardAsync keeps the raw JSON, so a signature over unknown fields verifies; expiry follows the headers", FetchAsync)
            };
            return new TestSuiteDescriptor(suiteId, "A2A Agent Card signatures", cases);
        }

        private static Task JcsVectorsAsync(CancellationToken ct)
        {
            string input = "{\"numbers\":[333333333.33333329,1E30,4.50,2e-3,0.000000000000000000000000001],\"string\":\"\\u20ac$\\u000F\\u000aA'\\u0042\\u0022\\u005c\\\\\\\"\\/\",\"literals\":[null,true,false]}";
            Equal("{\"literals\":[null,true,false],\"numbers\":[333333333.3333333,1e+30,4.5,0.002,1e-27],\"string\":\"\u20ac$\\u000f\\nA'B\\\"\\\\\\\\\\\"/\"}", Jcs(input));

            string sorting = "{\"\\u20ac\":\"Euro Sign\",\"\\r\":\"Carriage Return\",\"\\ufb33\":\"Hebrew Letter Dalet With Dagesh\",\"1\":\"One\",\"\\ud83d\\ude00\":\"Emoji: Grinning Face\",\"\\u0080\":\"Control\",\"\\u00f6\":\"Latin Small Letter O With Diaeresis\"}";
            Equal("{\"\\r\":\"Carriage Return\",\"1\":\"One\",\"\u0080\":\"Control\",\"\u00f6\":\"Latin Small Letter O With Diaeresis\",\"\u20ac\":\"Euro Sign\",\"\ud83d\ude00\":\"Emoji: Grinning Face\",\"\ufb33\":\"Hebrew Letter Dalet With Dagesh\"}", Jcs(sorting));
            Equal("[56,{\"1\":{\"\\n\":56,\"f\":{\"F\":5,\"f\":\"hi\"}},\"10\":{},\"111\":[{\"E\":\"no\",\"e\":\"yes\"}],\"A\":{},\"a\":{}}]", Jcs("[ 56 , {\"a\":{},\"A\":{},\"111\":[{\"e\":\"yes\",\"E\":\"no\"}],\"10\":{},\"1\":{\"f\":{\"f\":\"hi\",\"F\":5},\"\\n\":56.0}}]"));
            Equal("\"\\b\\t\\n\\f\\r\\u0000\\u001f\u007f<>&'+/\"", Jcs("\"\\b\\t\\n\\f\\r\\u0000\\u001f\\u007f<>&'+\\/\""));
            return Task.CompletedTask;
        }

        private static Task JcsNumbersAsync(CancellationToken ct)
        {
            Dictionary<string, string> samples = new Dictionary<string, string>
            {
                { "0", "0" }, { "-0", "0" }, { "-0.0", "0" }, { "5e-324", "5e-324" }, { "-5e-324", "-5e-324" }, { "1.7976931348623157e308", "1.7976931348623157e+308" },
                { "9007199254740992", "9007199254740992" }, { "-9007199254740992", "-9007199254740992" }, { "295147905179352830000", "295147905179352830000" },
                { "9.999999999999997e22", "9.999999999999997e+22" }, { "1e23", "1e+23" }, { "1.0000000000000001e23", "1.0000000000000001e+23" }, { "999999999999999700000", "999999999999999700000" },
                { "999999999999999900000", "999999999999999900000" }, { "1e21", "1e+21" }, { "1e20", "100000000000000000000" }, { "9.999999999999997e-7", "9.999999999999997e-7" }, { "0.000001", "0.000001" },
                { "0.0000001", "1e-7" }, { "0.00001234", "0.00001234" }, { "333333333.33333325", "333333333.33333325" }, { "1424953923781206.2", "1424953923781206.2" }, { "100", "100" }, { "1.50", "1.5" }, { "123e-2", "1.23" },
                { "1e-400", "0" }, { "0.1", "0.1" }, { "-1234.5e3", "-1234500" }
            };
            foreach (KeyValuePair<string, string> sample in samples) Equal(sample.Value, Jcs(sample.Key));

            // The text must read back as the same number.
            Random random = new Random(8785);
            for (int i = 0; i < 20000; i++)
            {
                double value = BitConverter.Int64BitsToDouble(random.NextInt64(Int64.MinValue, Int64.MaxValue));
                if (!Double.IsFinite(value)) continue;
                string text = Jcs(value.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                TestAssert.Equal(value, Double.Parse(text, System.Globalization.CultureInfo.InvariantCulture), text);
            }

            return Task.CompletedTask;
        }

        private static Task JcsRefusalsAsync(CancellationToken ct)
        {
            foreach (string json in new[] { "{\"a\":1,\"a\":2}", "{\"a\":1,\"\\u0061\":2}", "\"\\ud800\"", "\"\\udc00\\ud800\"", "{\"\\ud800\":1}", "1e999", "", "{", "[1,]", "NaN", new string('[', 300) + new string(']', 300) })
            {
                TestAssert.Throws<JsonException>(() => JsonCanonicalizer.Canonicalize(json), $"{(json.Length > 40 ? "Deep nesting" : json)} is refused.");
            }

            TestAssert.Throws<JsonException>(() => JsonCanonicalizer.Canonicalize("\"" + '\ud800' + "\""), "An unpaired surrogate in the text is refused.");
            TestAssert.Throws<ArgumentNullException>(() => JsonCanonicalizer.Canonicalize((string)null!), "Null is refused.");
            TestAssert.Throws<JsonException>(() => JsonCanonicalizer.Canonicalize(default(JsonElement)), "Undefined is refused.");
            int depth = JsonCanonicalizer.MaxDepth;
            Equal(new string('[', depth) + new string(']', depth), Jcs(new string('[', depth) + new string(']', depth)));
            return Task.CompletedTask;
        }

        private static Task SpecificationAsync(CancellationToken ct)
        {
            Equal(_SpecificationCanonical, Card(_SpecificationCard));
            Equal(_SpecificationCanonical, Card(_SpecificationCard.Replace("\"skills\"", "\"signatures\":[{\"protected\":\"a\",\"signature\":\"b\"}],\"skills\"")));
            return Task.CompletedTask;
        }

        private static Task PresenceAsync(CancellationToken ct)
        {
            Equal("{\"capabilities\":{},\"defaultInputModes\":[],\"defaultOutputModes\":[],\"description\":\"\",\"name\":\"\",\"skills\":[],\"supportedInterfaces\":[],\"version\":\"\"}", Card("{}"));
            string canonical = Card("{\"documentationUrl\":\"\",\"iconUrl\":null,\"provider\":{},\"securitySchemes\":{},\"securityRequirements\":[],\"capabilities\":{\"extendedAgentCard\":false,\"extensions\":[{\"uri\":\"u\",\"description\":\"\",\"required\":false}]},\"skills\":[{\"id\":\"s\",\"examples\":[],\"inputModes\":[]}],\"supportedInterfaces\":[{\"url\":\"u\",\"tenant\":\"\"}]}");
            Equal("{\"capabilities\":{\"extendedAgentCard\":false,\"extensions\":[{\"uri\":\"u\"}]},\"defaultInputModes\":[],\"defaultOutputModes\":[],\"description\":\"\",\"documentationUrl\":\"\",\"name\":\"\",\"provider\":{\"organization\":\"\",\"url\":\"\"},\"skills\":[{\"description\":\"\",\"id\":\"s\",\"name\":\"\",\"tags\":[]}],\"supportedInterfaces\":[{\"protocolBinding\":\"\",\"protocolVersion\":\"\",\"url\":\"u\"}],\"version\":\"\"}", canonical);

            string security = Card("{\"securitySchemes\":{\"o\":{\"oauth2SecurityScheme\":{\"description\":\"\",\"flows\":{\"clientCredentials\":{\"tokenUrl\":\"t\",\"refreshUrl\":\"\"}}}},\"m\":{\"mtlsSecurityScheme\":{}}},\"securityRequirements\":[{\"schemes\":{\"o\":{\"list\":[]},\"m\":{\"list\":[\"x\"]}}}]}");
            TestAssert.True(security.Contains("\"securityRequirements\":[{\"schemes\":{\"m\":{\"list\":[\"x\"]},\"o\":{}}}],\"securitySchemes\":{\"m\":{\"mtlsSecurityScheme\":{}},\"o\":{\"oauth2SecurityScheme\":{\"flows\":{\"clientCredentials\":{\"scopes\":{},\"tokenUrl\":\"t\"}}}}}", StringComparison.Ordinal), security);
            TestAssert.Throws<JsonException>(() => A2ACardCanonicalizer.Canonicalize("[]"), "A card is an object.");
            return Task.CompletedTask;
        }

        private static Task UnknownFieldsAsync(CancellationToken ct)
        {
            string canonical = Card("{\"x-new\":{\"b\":\"\",\"a\":[]},\"capabilities\":{\"future\":false,\"extensions\":[{\"uri\":\"u\",\"params\":{\"z\":\"\",\"y\":0,\"x\":{}}}]}}");
            TestAssert.True(canonical.Contains("\"x-new\":{\"a\":[],\"b\":\"\"}", StringComparison.Ordinal), canonical);
            TestAssert.True(canonical.Contains("{\"extensions\":[{\"params\":{\"x\":{},\"y\":0,\"z\":\"\"},\"uri\":\"u\"}],\"future\":false}", StringComparison.Ordinal), canonical);
            return Task.CompletedTask;
        }

        private static Task ModelAndWireAsync(CancellationToken ct)
        {
            AgentCard card = FullCard();
            string wire = JsonSerializer.Serialize(card, A2AJson.DefaultOptions);
            Equal(Encoding.UTF8.GetString(A2ACardCanonicalizer.Canonicalize(card)), Card(wire));
            AgentCard parsed = JsonSerializer.Deserialize<AgentCard>(wire, A2AJson.DefaultOptions)!;
            Equal(Card(wire), Encoding.UTF8.GetString(A2ACardCanonicalizer.Canonicalize(parsed)));
            return Task.CompletedTask;
        }

        private static Task SecurityRequirementsAsync(CancellationToken ct)
        {
            SecurityRequirement requirement = new SecurityRequirement { Schemes = new Dictionary<string, List<string>> { { "google", new List<string> { "openid" } }, { "key", new List<string>() } } };
            string json = JsonSerializer.Serialize(requirement, A2AJson.DefaultOptions);
            Equal("{\"schemes\":{\"google\":{\"list\":[\"openid\"]},\"key\":{\"list\":[]}}}", json);
            foreach (string text in new[] { json, "{\"schemes\":{\"google\":[\"openid\"],\"key\":{}}}" })
            {
                SecurityRequirement read = JsonSerializer.Deserialize<SecurityRequirement>(text, A2AJson.DefaultOptions)!;
                TestAssert.True(read.Schemes!["google"].Single() == "openid" && read.Schemes["key"].Count == 0, text);
            }

            TestAssert.Throws<JsonException>(() => JsonSerializer.Deserialize<SecurityRequirement>("{\"schemes\":{\"a\":1}}", A2AJson.DefaultOptions), "Other shapes are refused.");
            return Task.CompletedTask;
        }

        private static async Task AlgorithmsAsync(CancellationToken ct)
        {
            foreach (string algorithm in A2ASignatureAlgorithms.All)
            {
                using AsymmetricAlgorithm key = KeyFor(algorithm);
                using AsymmetricAlgorithm other = KeyFor(algorithm);
                AgentCard card = FullCard();
                A2ACardSigner signer = SignerFor("k1", algorithm, key);
                await signer.SignAsync(card, ct).ConfigureAwait(false);
                TestAssert.Equal(algorithm, signer.Algorithm);
                A2ACardVerifier verifier = new A2ACardVerifier(new A2ATrustedCardKeys(PublicOf("k1", key)));

                A2ACardVerificationResult good = await verifier.VerifyAsync(card, ct).ConfigureAwait(false);
                TestAssert.True(good.IsValid && good.Error == null && good.ValidSignature!.KeyId == "k1" && good.ValidSignature.Algorithm == algorithm, algorithm + ": " + good.Signatures.FirstOrDefault()?.Error);
                string json = JsonSerializer.Serialize(card, A2AJson.DefaultOptions);
                TestAssert.True((await verifier.VerifyAsync(json, ct).ConfigureAwait(false)).IsValid, "Also from JSON.");

                A2ACardVerificationResult changed = await verifier.VerifyAsync(json.Replace("Binding Test Agent", "Binding Test AgenT"), ct).ConfigureAwait(false);
                TestAssert.True(!changed.IsValid && changed.ValidSignature == null && changed.Error != null && changed.Signatures[0].Error!.Contains("does not match", StringComparison.Ordinal), "A changed card is refused.");
                A2ACardVerifier wrong = new A2ACardVerifier(new A2ATrustedCardKeys(PublicOf("k1", other)));
                TestAssert.False((await wrong.VerifyAsync(card, ct).ConfigureAwait(false)).IsValid, "Another key is refused.");
            }
        }

        private static Task SignerRulesAsync(CancellationToken ct)
        {
            using ECDsa p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using RSA small = RSA.Create(1024);
            using RSA rsa = RSA.Create(2048);
            Func<ReadOnlyMemory<byte>, CancellationToken, Task<byte[]>> sign = (data, token) => Task.FromResult(Array.Empty<byte>());
            TestAssert.Throws<ArgumentException>(() => A2ACardSigner.FromRsa("k", small), "A small RSA key is refused.");
            TestAssert.Throws<ArgumentException>(() => A2AJsonWebKey.FromRsa("k", small), "Also as a public key.");
            TestAssert.Throws<ArgumentException>(() => A2ACardSigner.FromRsa("k", rsa, "ES256"), "An algorithm for another key type is refused.");
            TestAssert.Throws<ArgumentException>(() => new A2ACardSigner("k", "HS256", sign), "Shared secrets are refused.");
            TestAssert.Throws<ArgumentException>(() => new A2ACardSigner("k", "none", sign), "none is refused.");
            TestAssert.Throws<ArgumentException>(() => A2ACardSigner.FromEcdsa("k", p256, "http://example.com/jwks"), "An http key set URL is refused.");
            TestAssert.Throws<ArgumentNullException>(() => A2ACardSigner.FromEcdsa("", p256), "A key needs an ID.");
            return TestAssert.ThrowsAsync<CryptographicException>(() => new A2ACardSigner("k", "ES256", sign).SignAsync(new AgentCard(), ct), "An empty signature is refused.");
        }

        private static async Task DelegateAsync(CancellationToken ct)
        {
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string? input = null;
            A2ACardSigner signer = new A2ACardSigner("vault", "ES256", async (data, token) =>
            {
                await Task.Yield();
                input = Encoding.ASCII.GetString(data.Span);
                return key.SignData(data.ToArray(), HashAlgorithmName.SHA256);
            }, "https://example.com/jwks.json");
            AgentCardSignature signature = await signer.CreateSignatureAsync(_SpecificationCard, ct).ConfigureAwait(false);
            Equal("{\"alg\":\"ES256\",\"typ\":\"JOSE\",\"kid\":\"vault\",\"jku\":\"https://example.com/jwks.json\"}", Encoding.UTF8.GetString(FromBase64Url(signature.Protected)));
            Equal(signature.Protected + "." + ToBase64Url(Encoding.UTF8.GetBytes(_SpecificationCanonical)), input!);
            TestAssert.True((await new A2ACardVerifier(new A2ATrustedCardKeys(PublicOf("vault", key))).VerifyAsync(WithSignatures(signature), ct).ConfigureAwait(false)).IsValid, "It verifies.");
        }

        private static async Task RotationAsync(CancellationToken ct)
        {
            using ECDsa oldKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using ECDsa newKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            AgentCard card = FullCard();
            await A2ACardSigner.FromEcdsa("old", oldKey).SignAsync(card, ct).ConfigureAwait(false);
            AgentCardSignature first = card.Signatures![0];
            await A2ACardSigner.FromEcdsa("new", newKey).SignAsync(card, ct).ConfigureAwait(false);
            TestAssert.True(card.Signatures.Count == 2 && ReferenceEquals(first, card.Signatures[0]), "Signing adds and keeps.");

            A2ACardVerificationResult onlyNew = await new A2ACardVerifier(new A2ATrustedCardKeys(PublicOf("new", newKey))).VerifyAsync(card, ct).ConfigureAwait(false);
            TestAssert.True(onlyNew.IsValid && onlyNew.ValidSignature!.Index == 1 && !onlyNew.Signatures[0].IsValid && onlyNew.Signatures[0].KeyId == "old", "The new key is enough.");
            A2ACardVerifier onlyP384 = new A2ACardVerifier(new A2ATrustedCardKeys(PublicOf("old", oldKey), PublicOf("new", newKey))) { AllowedAlgorithms = new[] { "ES384" } };
            TestAssert.Equal("The algorithm is not allowed.", (await onlyP384.VerifyAsync(card, ct).ConfigureAwait(false)).Signatures[0].Error);
            TestAssert.Throws<ArgumentException>(() => onlyP384.AllowedAlgorithms = new[] { "HS256" }, "Shared secrets cannot be allowed.");
        }

        private static async Task AttacksAsync(CancellationToken ct)
        {
            using RSA rsa = RSA.Create(2048);
            using ECDsa ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            A2AJsonWebKey bound = PublicOf("bound", rsa);
            bound.Algorithm = "PS256";
            A2ACardVerifier verifier = new A2ACardVerifier(new A2ATrustedCardKeys(PublicOf("rsa", rsa), PublicOf("ec", ec), bound));
            byte[] payload = Encoding.UTF8.GetBytes(_SpecificationCanonical);

            AgentCardSignature Sign(string header, Func<byte[], byte[]> sign)
            {
                string encoded = ToBase64Url(Encoding.UTF8.GetBytes(header));
                return new AgentCardSignature { Protected = encoded, Signature = ToBase64Url(sign(Encoding.ASCII.GetBytes(encoded + "." + ToBase64Url(payload)))) };
            }

            byte[] Ec(byte[] data) => ec.SignData(data, HashAlgorithmName.SHA256);
            byte[] Rsa(byte[] data) => rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            TestAssert.True((await verifier.VerifyAsync(WithSignatures(Sign("{\"alg\":\"ES256\",\"kid\":\"ec\"}", Ec)), ct).ConfigureAwait(false)).IsValid, "The helper makes valid signatures.");

            Dictionary<string, AgentCardSignature> attacks = new Dictionary<string, AgentCardSignature>
            {
                { "none", Sign("{\"alg\":\"none\",\"kid\":\"ec\"}", data => new byte[1]) },
                { "HMAC with the public key", Sign("{\"alg\":\"HS256\",\"kid\":\"rsa\"}", data => HMACSHA256.HashData(rsa.ExportSubjectPublicKeyInfo(), data)) },
                { "no algorithm", Sign("{\"kid\":\"ec\"}", Ec) },
                { "algorithm in another case", Sign("{\"alg\":\"es256\",\"kid\":\"ec\"}", Ec) },
                { "EC algorithm, RSA key", Sign("{\"alg\":\"ES256\",\"kid\":\"rsa\"}", Ec) },
                { "RSA algorithm, EC key", Sign("{\"alg\":\"RS256\",\"kid\":\"ec\"}", Rsa) },
                { "another curve's algorithm", Sign("{\"alg\":\"ES384\",\"kid\":\"ec\"}", data => ec.SignData(data, HashAlgorithmName.SHA384)) },
                { "key bound to another algorithm", Sign("{\"alg\":\"RS256\",\"kid\":\"bound\"}", Rsa) },
                { "crit", Sign("{\"alg\":\"ES256\",\"kid\":\"ec\",\"crit\":[\"x\"],\"x\":1}", Ec) },
                { "repeated alg", Sign("{\"alg\":\"none\",\"alg\":\"ES256\",\"kid\":\"ec\"}", Ec) },
                { "no key ID", Sign("{\"alg\":\"ES256\"}", Ec) },
                { "unknown key ID", Sign("{\"alg\":\"ES256\",\"kid\":\"mallory\"}", Ec) },
                { "embedded key", Sign("{\"alg\":\"ES256\",\"jwk\":" + JsonSerializer.Serialize(PublicOf("ec", ec), A2AJson.DefaultOptions) + "}", Ec) },
                { "DER signature", Sign("{\"alg\":\"ES256\",\"kid\":\"ec\"}", data => ec.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) },
                { "zero signature", Sign("{\"alg\":\"ES256\",\"kid\":\"ec\"}", data => new byte[64]) },
                { "header that is no object", Sign("[]", Ec) },
                { "header that is no JSON", Sign("x", Ec) },
                { "padded text", new AgentCardSignature { Protected = ToBase64Url(Encoding.UTF8.GetBytes("{\"alg\":\"ES256\",\"kid\":\"ec\"}")) + "=", Signature = "AAAA" } },
                { "empty values", new AgentCardSignature { Protected = "", Signature = "" } }
            };
            foreach (KeyValuePair<string, AgentCardSignature> attack in attacks)
            {
                A2ACardVerificationResult result = await verifier.VerifyAsync(WithSignatures(attack.Value), ct).ConfigureAwait(false);
                TestAssert.True(!result.IsValid && result.Signatures.Single().Error != null, attack.Key + " is refused.");
            }

            foreach (string card in new[] { _SpecificationCard, "x", "[]", "{\"signatures\":{}}", "{\"signatures\":[1,null,{},{\"protected\":1}]}", "{\"name\":\"a\",\"name\":\"b\",\"signatures\":[]}" })
            {
                A2ACardVerificationResult result = await verifier.VerifyAsync(card, ct).ConfigureAwait(false);
                TestAssert.True(!result.IsValid && result.Error != null, card + " is not verified.");
            }
        }

        private static async Task BoundsAsync(CancellationToken ct)
        {
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            AgentCardSignature good = await A2ACardSigner.FromEcdsa("k", key).CreateSignatureAsync(_SpecificationCard, ct).ConfigureAwait(false);
            AgentCardSignature bad = new AgentCardSignature { Protected = good.Protected, Signature = ToBase64Url(new byte[64]) };
            A2ACardVerifier verifier = new A2ACardVerifier(new A2ATrustedCardKeys(PublicOf("k", key)));
            AgentCardSignature[] within = Enumerable.Repeat(bad, 15).Append(good).ToArray();
            TestAssert.True((await verifier.VerifyAsync(WithSignatures(within), ct).ConfigureAwait(false)).IsValid, "The sixteenth is checked.");
            A2ACardVerificationResult beyond = await verifier.VerifyAsync(WithSignatures(within.Prepend(bad).ToArray()), ct).ConfigureAwait(false);
            TestAssert.True(!beyond.IsValid && beyond.Signatures.Count == 16, "The seventeenth is not.");
        }

        private static async Task KeyRulesAsync(CancellationToken ct)
        {
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            AgentCard card = FullCard();
            await A2ACardSigner.FromEcdsa("k", key).SignAsync(card, ct).ConfigureAwait(false);
            A2AJsonWebKey trusted = PublicOf("k", key);
            A2ATrustedCardKeys keys = new A2ATrustedCardKeys(trusted);
            A2ACardVerifier verifier = new A2ACardVerifier(keys);
            trusted.ExpiresAt = DateTimeOffset.UtcNow.AddHours(1);
            TestAssert.True((await verifier.VerifyAsync(card, ct).ConfigureAwait(false)).IsValid, "Not expired yet.");
            trusted.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
            TestAssert.Equal("The key has expired.", (await verifier.VerifyAsync(card, ct).ConfigureAwait(false)).Signatures[0].Error);
            trusted.ExpiresAt = null;
            trusted.Use = "enc";
            TestAssert.False((await verifier.VerifyAsync(card, ct).ConfigureAwait(false)).IsValid, "An encryption key is refused.");
            trusted.Use = "sig";
            trusted.X = ToBase64Url(new byte[32]);
            TestAssert.False((await verifier.VerifyAsync(card, ct).ConfigureAwait(false)).IsValid, "A point off the curve is refused.");
            TestAssert.True(keys.Remove("k"), "The key is revoked.");
            TestAssert.Equal("The key is not trusted or not known.", (await verifier.VerifyAsync(card, ct).ConfigureAwait(false)).Signatures[0].Error);
            TestAssert.Throws<ArgumentException>(() => keys.Add(new A2AJsonWebKey()), "A trusted key needs an ID.");
        }

        private static async Task ExternalFixtureAsync(CancellationToken ct)
        {
            A2AJsonWebKeySet keys = A2AJsonWebKeySet.Parse(CardSigningFixtures.PythonKeys);
            A2ACardVerifier verifier = new A2ACardVerifier(new A2ATrustedCardKeys(keys.Keys.ToArray()));
            A2ACardVerificationResult result = await verifier.VerifyAsync(CardSigningFixtures.PythonCard, ct).ConfigureAwait(false);
            TestAssert.True(result.Signatures.Count == 2 && result.Signatures.All(signature => signature.IsValid), String.Join("; ", result.Signatures.Select(signature => signature.Error)));
            TestAssert.False((await verifier.VerifyAsync(CardSigningFixtures.PythonCard.Replace("1.2.3", "1.2.4"), ct).ConfigureAwait(false)).IsValid, "A changed card is refused.");
        }

        private static Task KeySetAsync(CancellationToken ct)
        {
            using ECDsa ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using RSA rsa = RSA.Create(2048);
            A2AJsonWebKeySet set = new A2AJsonWebKeySet { Keys = new List<A2AJsonWebKey> { PublicOf("ec", ec), PublicOf("rsa", rsa) } };
            string json = set.ToJson();
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                string[] names = document.RootElement.GetProperty("keys").EnumerateArray().SelectMany(key => key.EnumerateObject()).Select(member => member.Name).Distinct().OrderBy(name => name, StringComparer.Ordinal).ToArray();
                TestAssert.Equal("crv,e,kid,kty,n,use,x,y", String.Join(",", names));
            }

            TestAssert.Equal(json, A2AJsonWebKeySet.Parse(json).ToJson());
            string mixed = json.Replace("{\"keys\":[", "{\"keys\":[{\"kty\":\"OKP\",\"crv\":\"Ed25519\",\"x\":\"AA\"},7,{\"kty\":\"EC\",\"kid\":\"private\",\"d\":\"c2VjcmV0\"},");
            A2AJsonWebKeySet read = A2AJsonWebKeySet.Parse(mixed);
            TestAssert.True(read.Keys.Count == 3 && !read.ToJson().Contains("c2VjcmV0", StringComparison.Ordinal), "Unknown kinds are skipped and private parts dropped.");
            foreach (string bad in new[] { "[]", "{}", "{\"keys\":1}", "x" }) TestAssert.Throws<JsonException>(() => A2AJsonWebKeySet.Parse(bad), bad + " is refused.");
            return Task.CompletedTask;
        }

        private static async Task JwksResolverAsync(CancellationToken ct)
        {
            using ECDsa first = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using ECDsa second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            A2AJsonWebKeySet published = new A2AJsonWebKeySet { Keys = new List<A2AJsonWebKey> { PublicOf("one", first) } };
            List<string> requests = new List<string>();
            using HttpClient http = new HttpClient(new AnsweringHandler(request =>
            {
                requests.Add(request.RequestUri!.ToString());
                return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(published.ToJson()) };
            }));
            A2AJwksCardKeyResolver resolver = new A2AJwksCardKeyResolver(http, "https://keys.example.com", "https://other.example.com:8443/");
            A2ACardVerifier verifier = new A2ACardVerifier(resolver);
            AgentCard card = FullCard();
            await A2ACardSigner.FromEcdsa("one", first, "https://keys.example.com/jwks.json").SignAsync(card, ct).ConfigureAwait(false);
            for (int i = 0; i < 3; i++) TestAssert.True((await verifier.VerifyAsync(card, ct).ConfigureAwait(false)).IsValid, "The key is found.");
            TestAssert.Equal(1, requests.Count, "The set is cached.");

            foreach (string? url in new[] { null, "", "x", "http://keys.example.com/jwks.json", "https://keys.example.com:444/jwks.json", "https://keys.example.com.evil.test/", "https://user@keys.example.com/jwks.json", "https://evil.test/https://keys.example.com/" })
            {
                TestAssert.Null(await resolver.ResolveAsync(new A2ACardKeyRequest("one", "ES256", url), ct).ConfigureAwait(false), url + " is not asked.");
            }

            TestAssert.Equal(1, requests.Count, "No other origin is contacted.");
            TestAssert.NotNull(await resolver.ResolveAsync(new A2ACardKeyRequest("one", "ES256", "https://OTHER.example.com:8443/k"), ct).ConfigureAwait(false), "A listed port works.");

            // A key that is missing from a set fetched just now is not asked for again at once; with no caching it is.
            published.Keys.Add(PublicOf("two", second));
            A2ACardKeyRequest rotated = new A2ACardKeyRequest("two", "ES256", "https://keys.example.com/jwks.json");
            TestAssert.Null(await resolver.ResolveAsync(rotated, ct).ConfigureAwait(false), "Unknown keys do not cause a request each.");
            TestAssert.Equal(2, requests.Count);
            resolver.CacheDuration = TimeSpan.Zero;
            TestAssert.NotNull(await resolver.ResolveAsync(rotated, ct).ConfigureAwait(false), "An expired set is fetched again.");
            TestAssert.Equal(3, requests.Count);

            TestAssert.Throws<ArgumentException>(() => new A2AJwksCardKeyResolver(http), "An origin is required.");
            foreach (string bad in new[] { "http://keys.example.com", "keys.example.com", "https://keys.example.com/path" }) TestAssert.Throws<ArgumentException>(() => new A2AJwksCardKeyResolver(http, bad), bad + " is no https origin.");
        }

        private static async Task JwksFailuresAsync(CancellationToken ct)
        {
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string keys = new A2AJsonWebKeySet { Keys = new List<A2AJsonWebKey> { PublicOf("k", key) } }.ToJson();
            AgentCard card = FullCard();
            await A2ACardSigner.FromEcdsa("k", key, "https://keys.example.com/jwks.json").SignAsync(card, ct).ConfigureAwait(false);
            Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> failures = new Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>>
            {
                { "status", request => new HttpResponseMessage(HttpStatusCode.InternalServerError) { RequestMessage = request } },
                { "size", request => new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(keys + new string(' ', 2000)) } },
                { "redirect", request => new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://evil.test/jwks.json"), Content = new StringContent(keys) } },
                { "JSON", request => new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent("<html>") } },
                { "exception", request => throw new HttpRequestException("down") }
            };
            foreach (KeyValuePair<string, Func<HttpRequestMessage, HttpResponseMessage>> failure in failures)
            {
                int requests = 0;
                using HttpClient http = new HttpClient(new AnsweringHandler(request =>
                {
                    requests++;
                    return failure.Value(request);
                }));
                A2ACardVerifier verifier = new A2ACardVerifier(new A2AJwksCardKeyResolver(http, "https://keys.example.com") { MaxResponseSize = 1024 });
                for (int i = 0; i < 2; i++)
                {
                    A2ACardVerificationResult result = await verifier.VerifyAsync(card, ct).ConfigureAwait(false);
                    TestAssert.True(!result.IsValid && result.Signatures[0].Error != null, failure.Key + " fails the signature.");
                }

                TestAssert.Equal(1, requests, failure.Key + " is not asked for again at once.");
            }
        }

        private static async Task FetchAsync(CancellationToken ct)
        {
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string newer = _SpecificationCard.Replace("{\"name\"", "{\"futureField\":{\"x\":1},\"name\"");
            AgentCardSignature signature = await A2ACardSigner.FromEcdsa("k", key).CreateSignatureAsync(newer, ct).ConfigureAwait(false);
            string served = WithSignatures(newer, signature);
            HttpResponseMessage? next = null;
            using HttpClient http = new HttpClient(new AnsweringHandler(request =>
            {
                next!.RequestMessage = request;
                return next;
            }));
            using A2ACardResolver resolver = new A2ACardResolver(http);
            A2ACardVerifier verifier = new A2ACardVerifier(new A2ATrustedCardKeys(PublicOf("k", key)));

            next = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(served) };
            A2ACardFetchResult fetched = await resolver.FetchAgentCardAsync("https://agent.example.com/", token: ct).ConfigureAwait(false);
            TestAssert.True(fetched.Json == served && fetched.Card.Name == "Example Agent" && fetched.ETag == null && fetched.ExpiresAt == null, "The card comes with its JSON.");
            TestAssert.True((await verifier.VerifyAsync(fetched.Json, ct).ConfigureAwait(false)).IsValid, "The raw JSON verifies.");
            TestAssert.False((await verifier.VerifyAsync(fetched.Card, ct).ConfigureAwait(false)).IsValid, "The parsed card lost a signed field.");

            Dictionary<string, TimeSpan> ages = new Dictionary<string, TimeSpan> { { "max-age=600", TimeSpan.FromMinutes(10) }, { "no-cache", TimeSpan.Zero }, { "no-store, max-age=600", TimeSpan.Zero } };
            foreach (KeyValuePair<string, TimeSpan> age in ages)
            {
                next = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(served) };
                next.Headers.TryAddWithoutValidation("Cache-Control", age.Key);
                DateTimeOffset expires = (await resolver.FetchAgentCardAsync("https://agent.example.com", token: ct).ConfigureAwait(false)).ExpiresAt!.Value;
                TestAssert.True((expires - DateTimeOffset.UtcNow - age.Value).Duration() < TimeSpan.FromSeconds(30), $"{age.Key}: {expires}");
            }

            next = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(served) };
            next.Headers.TryAddWithoutValidation("Date", "Mon, 01 Jan 2024 00:00:00 GMT");
            next.Content.Headers.TryAddWithoutValidation("Expires", "Mon, 01 Jan 2024 01:00:00 GMT");
            DateTimeOffset relative = (await resolver.FetchAgentCardAsync("https://agent.example.com", token: ct).ConfigureAwait(false)).ExpiresAt!.Value;
            TestAssert.True((relative - DateTimeOffset.UtcNow - TimeSpan.FromHours(1)).Duration() < TimeSpan.FromSeconds(30), "Expires counts from the server's own date.");

            resolver.MaxResponseSize = 1024;
            next = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(served + new string(' ', 2000)) };
            await TestAssert.ThrowsAsync<HttpRequestException>(() => resolver.FetchAgentCardAsync("https://agent.example.com", token: ct), "A large card is refused.").ConfigureAwait(false);
            next = new HttpResponseMessage(HttpStatusCode.NotModified);
            await TestAssert.ThrowsAsync<HttpRequestException>(() => resolver.FetchAgentCardAsync("https://agent.example.com", token: ct), "304 without an earlier card is an error.").ConfigureAwait(false);
        }

        private static AgentCard FullCard()
        {
            AgentCard card = A2ABindingFixture.CreateCard("https://agent.example.com");
            card.Capabilities!.Extensions = new List<AgentExtension> { new AgentExtension { Uri = "https://example.com/ext", Required = false } };
            card.SecurityRequirements = new List<SecurityRequirement> { new SecurityRequirement { Schemes = new Dictionary<string, List<string>> { { "key", new List<string>() } } } };
            card.Description = "Gr\u00fc\u00dfe \ud83d\ude00 <&>";
            return card;
        }

        private static AsymmetricAlgorithm KeyFor(string algorithm)
        {
            return algorithm switch
            {
                "ES256" => ECDsa.Create(ECCurve.NamedCurves.nistP256),
                "ES384" => ECDsa.Create(ECCurve.NamedCurves.nistP384),
                "ES512" => ECDsa.Create(ECCurve.NamedCurves.nistP521),
                _ => RSA.Create(2048)
            };
        }

        private static A2ACardSigner SignerFor(string keyId, string algorithm, AsymmetricAlgorithm key)
        {
            return key is ECDsa ec ? A2ACardSigner.FromEcdsa(keyId, ec) : A2ACardSigner.FromRsa(keyId, (RSA)key, algorithm);
        }

        private static A2AJsonWebKey PublicOf(string keyId, AsymmetricAlgorithm key)
        {
            return key is ECDsa ec ? A2AJsonWebKey.FromEcdsa(keyId, ec) : A2AJsonWebKey.FromRsa(keyId, (RSA)key);
        }

        private static string WithSignatures(params AgentCardSignature[] signatures) => WithSignatures(_SpecificationCard, signatures);

        private static string WithSignatures(string card, params AgentCardSignature[] signatures)
        {
            return "{\"signatures\":" + JsonSerializer.Serialize(signatures.ToList(), A2AJson.DefaultOptions) + "," + card.Substring(1);
        }

        private static string Jcs(string json) => Encoding.UTF8.GetString(JsonCanonicalizer.Canonicalize(json));

        private static string Card(string json) => Encoding.UTF8.GetString(A2ACardCanonicalizer.Canonicalize(json));

        private static void Equal(string expected, string actual) => TestAssert.Equal(expected, actual, $"Expected {expected}\nbut got  {actual}");

        private static string ToBase64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[] FromBase64Url(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '='));

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "a2a", "a2a-signing" });
        }
    }
}
