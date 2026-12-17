namespace Voltaic.A2A
{
    using System;
    using System.Security.Cryptography;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// A public key as a JSON Web Key (RFC 7517), for Agent Card signatures. It holds elliptic-curve and RSA public keys only:
    /// there is no member for a private part, so publishing one cannot leak it, and private members in JSON that is read are
    /// dropped. Not thread-safe while it is being changed.
    /// </summary>
    public sealed class A2AJsonWebKey
    {
        /// <summary>
        /// Gets or sets the key type (<c>kty</c>): <c>EC</c> or <c>RSA</c>. Default is an empty string.
        /// </summary>
        [JsonPropertyName("kty")]
        public string KeyType { get; set; } = String.Empty;

        /// <summary>
        /// Gets or sets the key ID (<c>kid</c>), which a signature names. Null when the key has none.
        /// </summary>
        [JsonPropertyName("kid")]
        public string? KeyId { get; set; }

        /// <summary>
        /// Gets or sets the algorithm the key is for (<c>alg</c>). When set, signatures with another algorithm are refused. Null
        /// allows any algorithm that fits the key.
        /// </summary>
        [JsonPropertyName("alg")]
        public string? Algorithm { get; set; }

        /// <summary>
        /// Gets or sets what the key is for (<c>use</c>). Verification refuses a key with a value other than <c>sig</c> or null.
        /// </summary>
        [JsonPropertyName("use")]
        public string? Use { get; set; }

        /// <summary>
        /// Gets or sets the curve of an elliptic-curve key (<c>crv</c>): <c>P-256</c>, <c>P-384</c>, or <c>P-521</c>. Null for
        /// RSA.
        /// </summary>
        [JsonPropertyName("crv")]
        public string? Curve { get; set; }

        /// <summary>
        /// Gets or sets the x coordinate of an elliptic-curve key (<c>x</c>), base64url-encoded. Null for RSA.
        /// </summary>
        [JsonPropertyName("x")]
        public string? X { get; set; }

        /// <summary>
        /// Gets or sets the y coordinate of an elliptic-curve key (<c>y</c>), base64url-encoded. Null for RSA.
        /// </summary>
        [JsonPropertyName("y")]
        public string? Y { get; set; }

        /// <summary>
        /// Gets or sets the modulus of an RSA key (<c>n</c>), base64url-encoded. Null for elliptic-curve keys.
        /// </summary>
        [JsonPropertyName("n")]
        public string? Modulus { get; set; }

        /// <summary>
        /// Gets or sets the exponent of an RSA key (<c>e</c>), base64url-encoded. Null for elliptic-curve keys.
        /// </summary>
        [JsonPropertyName("e")]
        public string? Exponent { get; set; }

        /// <summary>
        /// Gets or sets when the key stops being valid. Verification refuses it from then on. This is the application's own
        /// setting and not part of the JSON. Default is null, which means it does not expire.
        /// </summary>
        [JsonIgnore]
        public DateTimeOffset? ExpiresAt { get; set; }

        /// <summary>
        /// Creates a key from the public part of an ECDSA key.
        /// </summary>
        /// <param name="keyId">The key ID. Must not be null or empty.</param>
        /// <param name="key">The key, on curve P-256, P-384, or P-521. Must not be null. Only its public part is read.</param>
        /// <returns>The public key.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="keyId"/> is null or empty or <paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the key uses another curve.</exception>
        public static A2AJsonWebKey FromEcdsa(string keyId, ECDsa key)
        {
            if (String.IsNullOrEmpty(keyId)) throw new ArgumentNullException(nameof(keyId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            ECParameters parameters = key.ExportParameters(false);
            string curve = A2ASignatureAlgorithms.CurveName(parameters.Curve) ?? throw new ArgumentException("The key must use curve P-256, P-384, or P-521.", nameof(key));
            return new A2AJsonWebKey
            {
                KeyType = "EC",
                KeyId = keyId,
                Use = "sig",
                Curve = curve,
                X = Base64UrlText.Encode(parameters.Q.X),
                Y = Base64UrlText.Encode(parameters.Q.Y)
            };
        }

        /// <summary>
        /// Creates a key from the public part of an RSA key.
        /// </summary>
        /// <param name="keyId">The key ID. Must not be null or empty.</param>
        /// <param name="key">The key, of at least 2048 bits. Must not be null. Only its public part is read.</param>
        /// <returns>The public key.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="keyId"/> is null or empty or <paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the key is smaller than 2048 bits.</exception>
        public static A2AJsonWebKey FromRsa(string keyId, RSA key)
        {
            if (String.IsNullOrEmpty(keyId)) throw new ArgumentNullException(nameof(keyId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (key.KeySize < A2ASignatureAlgorithms.MinimumRsaKeySize) throw new ArgumentException("An RSA key must have at least 2048 bits.", nameof(key));
            RSAParameters parameters = key.ExportParameters(false);
            return new A2AJsonWebKey
            {
                KeyType = "RSA",
                KeyId = keyId,
                Use = "sig",
                Modulus = Base64UrlText.Encode(parameters.Modulus),
                Exponent = Base64UrlText.Encode(parameters.Exponent)
            };
        }

        // Returns null when the signature is valid, or why it is not.
        internal string? Verify(string algorithm, byte[] data, byte[] signature)
        {
            if (Algorithm != null && Algorithm != algorithm) return "The key is for another algorithm.";
            if (Use != null && Use != "sig") return "The key is not for signatures.";
            if (ExpiresAt != null && ExpiresAt <= DateTimeOffset.UtcNow) return "The key has expired.";

            string? curve = A2ASignatureAlgorithms.CurveOf(algorithm);
            if (KeyType != (curve == null ? "RSA" : "EC") || (curve != null && Curve != curve)) return "The algorithm does not fit the key.";
            try
            {
                return (curve == null ? VerifyRsa(algorithm, data, signature) : VerifyEcdsa(algorithm, data, signature)) ? null : "The signature does not match the card.";
            }
            catch (Exception ex) when (ex is CryptographicException || ex is ArgumentException || ex is PlatformNotSupportedException)
            {
                return "The key is not usable.";
            }
        }

        private bool VerifyEcdsa(string algorithm, byte[] data, byte[] signature)
        {
            ECCurve curve = algorithm == A2ASignatureAlgorithms.ES256 ? ECCurve.NamedCurves.nistP256 : algorithm == A2ASignatureAlgorithms.ES384 ? ECCurve.NamedCurves.nistP384 : ECCurve.NamedCurves.nistP521;
            ECPoint point = new ECPoint { X = Base64UrlText.Decode(X), Y = Base64UrlText.Decode(Y) };
            if (point.X == null || point.Y == null) throw new CryptographicException("The key has no valid coordinates.");
            using ECDsa key = ECDsa.Create(new ECParameters { Curve = curve, Q = point });
            return signature.Length == (key.KeySize + 7) / 8 * 2 && key.VerifyData(data, signature, A2ASignatureAlgorithms.HashOf(algorithm), DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        private bool VerifyRsa(string algorithm, byte[] data, byte[] signature)
        {
            byte[]? modulus = Base64UrlText.Decode(Modulus);
            byte[]? exponent = Base64UrlText.Decode(Exponent);

            // Larger keys and exponents only cost time, which a key set from elsewhere must not be able to demand.
            if (modulus == null || exponent == null || exponent.Length > 4 || modulus.Length > 1024) throw new CryptographicException("The key has no valid modulus or exponent.");
            using RSA key = RSA.Create(new RSAParameters { Modulus = modulus, Exponent = exponent });
            if (key.KeySize < A2ASignatureAlgorithms.MinimumRsaKeySize) throw new CryptographicException("The key is too small.");
            return key.VerifyData(data, signature, A2ASignatureAlgorithms.HashOf(algorithm), A2ASignatureAlgorithms.PaddingOf(algorithm));
        }
    }
}
