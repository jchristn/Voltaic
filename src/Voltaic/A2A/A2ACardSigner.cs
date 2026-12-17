namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    /// <summary>
    /// Signs Agent Cards (A2A v1.0 section 8.4). Create one from a key, or from a function that signs bytes when the key stays
    /// in a hardware module or a key service. The signer does not own the key and never exports its private part. As
    /// thread-safe as the key or function it uses.
    /// </summary>
    public sealed class A2ACardSigner
    {
        private readonly Func<ReadOnlyMemory<byte>, CancellationToken, Task<byte[]>> _Sign;

        /// <summary>
        /// Initializes a new instance of the <see cref="A2ACardSigner"/> class that signs through a function.
        /// </summary>
        /// <param name="keyId">The key ID (<c>kid</c>) verifiers look the key up by. Must not be null or empty.</param>
        /// <param name="algorithm">One of <see cref="A2ASignatureAlgorithms"/>.</param>
        /// <param name="sign">Signs the bytes it is given (it does its own hashing) and returns the signature. ECDSA signatures must be in the fixed-length <c>r || s</c> form that JWS uses, not DER. Must not be null.</param>
        /// <param name="jwksUrl">The <c>https</c> URL of the key set that holds the public key (<c>jku</c>). Null (the default) leaves it out.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="keyId"/> is null or empty, or <paramref name="sign"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when <paramref name="algorithm"/> is not supported or <paramref name="jwksUrl"/> is not an https URL.</exception>
        public A2ACardSigner(string keyId, string algorithm, Func<ReadOnlyMemory<byte>, CancellationToken, Task<byte[]>> sign, string? jwksUrl = null)
        {
            if (String.IsNullOrEmpty(keyId)) throw new ArgumentNullException(nameof(keyId));
            if (algorithm == null || !A2ASignatureAlgorithms.IsSupported(algorithm)) throw new ArgumentException($"The algorithm '{algorithm}' is not supported.", nameof(algorithm));
            if (jwksUrl != null && (!Uri.TryCreate(jwksUrl, UriKind.Absolute, out Uri? url) || url.Scheme != Uri.UriSchemeHttps)) throw new ArgumentException("The key set URL must be an https URL.", nameof(jwksUrl));
            KeyId = keyId;
            Algorithm = algorithm;
            JwksUrl = jwksUrl;
            _Sign = sign ?? throw new ArgumentNullException(nameof(sign));
        }

        /// <summary>
        /// Gets the key ID.
        /// </summary>
        public string KeyId { get; }

        /// <summary>
        /// Gets the algorithm.
        /// </summary>
        public string Algorithm { get; }

        /// <summary>
        /// Gets the URL of the key set, or null.
        /// </summary>
        public string? JwksUrl { get; }

        /// <summary>
        /// Creates a signer for an ECDSA key. The curve decides the algorithm: ES256, ES384, or ES512.
        /// </summary>
        /// <param name="keyId">The key ID. Must not be null or empty.</param>
        /// <param name="key">The private key, on curve P-256, P-384, or P-521. Must not be null, and must not be disposed while the signer is used.</param>
        /// <param name="jwksUrl">The <c>https</c> URL of the key set that holds the public key. Null (the default) leaves it out.</param>
        /// <returns>The signer.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="keyId"/> is null or empty, or <paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the key uses another curve or <paramref name="jwksUrl"/> is not an https URL.</exception>
        public static A2ACardSigner FromEcdsa(string keyId, ECDsa key, string? jwksUrl = null)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            string algorithm = A2ASignatureAlgorithms.CurveName(key.ExportParameters(false).Curve) switch
            {
                "P-256" => A2ASignatureAlgorithms.ES256,
                "P-384" => A2ASignatureAlgorithms.ES384,
                "P-521" => A2ASignatureAlgorithms.ES512,
                _ => throw new ArgumentException("The key must use curve P-256, P-384, or P-521.", nameof(key))
            };
            HashAlgorithmName hash = A2ASignatureAlgorithms.HashOf(algorithm);
            return new A2ACardSigner(keyId, algorithm, (data, token) => Task.FromResult(key.SignData(data.ToArray(), hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)), jwksUrl);
        }

        /// <summary>
        /// Creates a signer for an RSA key.
        /// </summary>
        /// <param name="keyId">The key ID. Must not be null or empty.</param>
        /// <param name="key">The private key, of at least 2048 bits. Must not be null, and must not be disposed while the signer is used.</param>
        /// <param name="algorithm"><see cref="A2ASignatureAlgorithms.PS256"/> (the default) or <see cref="A2ASignatureAlgorithms.RS256"/>.</param>
        /// <param name="jwksUrl">The <c>https</c> URL of the key set that holds the public key. Null (the default) leaves it out.</param>
        /// <returns>The signer.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="keyId"/> is null or empty, or <paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the key is smaller than 2048 bits, the algorithm is not an RSA one, or <paramref name="jwksUrl"/> is not an https URL.</exception>
        public static A2ACardSigner FromRsa(string keyId, RSA key, string algorithm = A2ASignatureAlgorithms.PS256, string? jwksUrl = null)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (key.KeySize < A2ASignatureAlgorithms.MinimumRsaKeySize) throw new ArgumentException("An RSA key must have at least 2048 bits.", nameof(key));
            if (algorithm != A2ASignatureAlgorithms.PS256 && algorithm != A2ASignatureAlgorithms.RS256) throw new ArgumentException($"The algorithm '{algorithm}' does not fit an RSA key.", nameof(algorithm));
            HashAlgorithmName hash = A2ASignatureAlgorithms.HashOf(algorithm);
            RSASignaturePadding padding = A2ASignatureAlgorithms.PaddingOf(algorithm);
            return new A2ACardSigner(keyId, algorithm, (data, token) => Task.FromResult(key.SignData(data.ToArray(), hash, padding)), jwksUrl);
        }

        /// <summary>
        /// Signs a card and adds the signature to <see cref="AgentCard.Signatures"/>, after the ones that are there. Sign with
        /// two keys to overlap them while you rotate. Any later change to the card, other than another signature, makes the
        /// signature invalid.
        /// </summary>
        /// <param name="card">The finished card. Must not be null.</param>
        /// <param name="token">Cancellation token, passed to the signing function.</param>
        /// <returns>A task that completes when the signature was added.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="card"/> is null.</exception>
        /// <exception cref="JsonException">Thrown when the card has no canonical form.</exception>
        /// <exception cref="CryptographicException">Thrown when signing fails.</exception>
        public async Task SignAsync(AgentCard card, CancellationToken token = default)
        {
            AgentCardSignature signature = await CreateSignatureAsync(A2ACardCanonicalizer.Canonicalize(card), token).ConfigureAwait(false);

            // A new list, because a server may be writing the card out at this moment.
            List<AgentCardSignature> signatures = new List<AgentCardSignature>(card.Signatures ?? new List<AgentCardSignature>()) { signature };
            card.Signatures = signatures;
        }

        /// <summary>
        /// Creates a signature for a card in JSON form without changing it.
        /// </summary>
        /// <param name="cardJson">The JSON of the card. Must not be null.</param>
        /// <param name="token">Cancellation token, passed to the signing function.</param>
        /// <returns>The signature, to be added to the card's <c>signatures</c>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="cardJson"/> is null.</exception>
        /// <exception cref="JsonException">Thrown when the text is not a JSON object or has no canonical form.</exception>
        /// <exception cref="CryptographicException">Thrown when signing fails.</exception>
        public Task<AgentCardSignature> CreateSignatureAsync(string cardJson, CancellationToken token = default)
        {
            return CreateSignatureAsync(A2ACardCanonicalizer.Canonicalize(cardJson), token);
        }

        internal static byte[] SigningInput(string protectedHeader, byte[] payload)
        {
            return Encoding.ASCII.GetBytes(protectedHeader + "." + Base64UrlText.Encode(payload));
        }

        private async Task<AgentCardSignature> CreateSignatureAsync(byte[] payload, CancellationToken token)
        {
            string header = Base64UrlText.Encode(Header());
            byte[] signature = await _Sign(SigningInput(header, payload), token).ConfigureAwait(false);
            if (signature == null || signature.Length == 0) throw new CryptographicException("The signing function returned no signature.");
            return new AgentCardSignature { Protected = header, Signature = Base64UrlText.Encode(signature) };
        }

        private byte[] Header()
        {
            using MemoryStream stream = new MemoryStream();
            using (Utf8JsonWriter writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("alg", Algorithm);
                writer.WriteString("typ", "JOSE");
                writer.WriteString("kid", KeyId);
                if (JwksUrl != null) writer.WriteString("jku", JwksUrl);
                writer.WriteEndObject();
            }

            return stream.ToArray();
        }
    }
}
