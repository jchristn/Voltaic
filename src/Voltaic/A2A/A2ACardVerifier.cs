namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    /// <summary>
    /// Verifies Agent Card signatures (A2A v1.0 section 8.4.3). A card is verified when at least one signature is valid with a
    /// key from the resolver. Keys inside the card are never used. Thread-safe once configured.
    /// </summary>
    public sealed class A2ACardVerifier
    {
        // Each signature may cost a key lookup over the network, so a card cannot ask for any number of them.
        private const int _MaxSignatures = 16;
        private readonly IA2ACardKeyResolver _Resolver;
        private IReadOnlyCollection<string> _AllowedAlgorithms = A2ASignatureAlgorithms.All;

        /// <summary>
        /// Initializes a new instance of the <see cref="A2ACardVerifier"/> class.
        /// </summary>
        /// <param name="resolver">Finds the trusted key for a signature. Must not be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="resolver"/> is null.</exception>
        public A2ACardVerifier(IA2ACardKeyResolver resolver)
        {
            _Resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        }

        /// <summary>
        /// Gets or sets the algorithms that are accepted. Default is <see cref="A2ASignatureAlgorithms.All"/>. Unsigned
        /// (<c>none</c>) and shared-secret algorithms cannot be allowed.
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when set to null.</exception>
        /// <exception cref="ArgumentException">Thrown when a value is not in <see cref="A2ASignatureAlgorithms.All"/>.</exception>
        public IReadOnlyCollection<string> AllowedAlgorithms
        {
            get => _AllowedAlgorithms;
            set
            {
                if (value == null) throw new ArgumentNullException(nameof(value));
                string? unknown = value.FirstOrDefault(algorithm => !A2ASignatureAlgorithms.IsSupported(algorithm));
                if (unknown != null) throw new ArgumentException($"The algorithm '{unknown}' is not supported.", nameof(value));
                _AllowedAlgorithms = value.ToArray();
            }
        }

        /// <summary>
        /// Verifies a card from the JSON that was received, for example <see cref="A2ACardFetchResult.Json"/>. At most 16
        /// signatures are checked.
        /// </summary>
        /// <param name="cardJson">The JSON of the card. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The result. A card that is not valid JSON, has no signatures, or fails every check is reported here, not thrown.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="cardJson"/> is null.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is canceled.</exception>
        public async Task<A2ACardVerificationResult> VerifyAsync(string cardJson, CancellationToken token = default)
        {
            if (cardJson == null) throw new ArgumentNullException(nameof(cardJson));
            List<A2ACardSignatureResult> results = new List<A2ACardSignatureResult>();
            try
            {
                using JsonDocument document = JsonDocument.Parse(cardJson, JsonLimits.Document);
                byte[] payload = A2ACardCanonicalizer.Canonicalize(document.RootElement);
                if (!document.RootElement.TryGetProperty("signatures", out JsonElement signatures) || signatures.ValueKind != JsonValueKind.Array) return new A2ACardVerificationResult(results, null);

                foreach (JsonElement signature in signatures.EnumerateArray().Take(_MaxSignatures))
                {
                    token.ThrowIfCancellationRequested();
                    results.Add(await VerifySignatureAsync(results.Count, signature, payload, token).ConfigureAwait(false));
                }

                return new A2ACardVerificationResult(results, null);
            }
            catch (JsonException ex)
            {
                return new A2ACardVerificationResult(results, "The card cannot be canonicalized: " + ex.Message);
            }
        }

        /// <summary>
        /// Verifies a card object. Use this for cards your application made; a card that was received and parsed has lost any
        /// field Voltaic does not know, and a signature that covers one does not match any more. Verify those with
        /// <see cref="VerifyAsync(String, CancellationToken)"/>.
        /// </summary>
        /// <param name="card">The card. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The result.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="card"/> is null.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is canceled.</exception>
        public Task<A2ACardVerificationResult> VerifyAsync(AgentCard card, CancellationToken token = default)
        {
            if (card == null) throw new ArgumentNullException(nameof(card));
            return VerifyAsync(VoltaicJsonSerializer.Serialize(card, A2AJson.DefaultOptions), token);
        }

        private async Task<A2ACardSignatureResult> VerifySignatureAsync(int index, JsonElement signature, byte[] payload, CancellationToken token)
        {
            string? keyId = null;
            string? algorithm = null;
            string? jwksUrl = null;
            string? error;
            try
            {
                string protectedHeader = TextOf(signature, "protected") ?? String.Empty;
                byte[]? headerBytes = Base64UrlText.Decode(protectedHeader);
                byte[]? signatureBytes = Base64UrlText.Decode(TextOf(signature, "signature"));
                if (headerBytes == null || signatureBytes == null) return new A2ACardSignatureResult(index, null, null, null, "The signature is not base64url text.");

                using JsonDocument document = JsonDocument.Parse(headerBytes);
                if (document.RootElement.ValueKind != JsonValueKind.Object) return new A2ACardSignatureResult(index, null, null, null, "The protected header is not a JSON object.");

                // Also refuses a repeated member, which two readers could understand differently.
                JsonCanonicalizer.Members(document.RootElement);
                keyId = TextOf(document.RootElement, "kid");
                algorithm = TextOf(document.RootElement, "alg");
                jwksUrl = TextOf(document.RootElement, "jku");

                if (document.RootElement.TryGetProperty("crit", out JsonElement _)) error = "The signature needs a header extension that is not supported.";
                else if (algorithm == null || !_AllowedAlgorithms.Contains(algorithm, StringComparer.Ordinal)) error = "The algorithm is not allowed.";
                else if (String.IsNullOrEmpty(keyId)) error = "The signature names no key.";
                else
                {
                    A2AJsonWebKey? key = await _Resolver.ResolveAsync(new A2ACardKeyRequest(keyId, algorithm, jwksUrl), token).ConfigureAwait(false);
                    error = key == null ? "The key is not trusted or not known." : key.Verify(algorithm, A2ACardSigner.SigningInput(protectedHeader, payload), signatureBytes);
                }
            }
            catch (JsonException)
            {
                error = "The signature or its protected header is not valid.";
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                error = "The key could not be found: " + ex.Message;
            }

            return new A2ACardSignatureResult(index, keyId, algorithm, jwksUrl, error);
        }

        private static string? TextOf(JsonElement value, string name)
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out JsonElement member) || member.ValueKind == JsonValueKind.Null) return null;
            if (member.ValueKind != JsonValueKind.String) throw new JsonException($"The member '{name}' must be a string.");
            try
            {
                return member.GetString();
            }
            catch (InvalidOperationException ex)
            {
                throw new JsonException($"The member '{name}' is not valid Unicode text.", ex);
            }
        }
    }
}
