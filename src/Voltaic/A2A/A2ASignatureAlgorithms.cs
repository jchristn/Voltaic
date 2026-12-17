namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Cryptography;

    /// <summary>
    /// The JWS algorithms (RFC 7518) supported for Agent Card signatures. All are asymmetric: a shared secret cannot show who
    /// signed a card.
    /// </summary>
    public static class A2ASignatureAlgorithms
    {
        /// <summary>ECDSA with the P-256 curve and SHA-256.</summary>
        public const string ES256 = "ES256";

        /// <summary>ECDSA with the P-384 curve and SHA-384.</summary>
        public const string ES384 = "ES384";

        /// <summary>ECDSA with the P-521 curve and SHA-512.</summary>
        public const string ES512 = "ES512";

        /// <summary>RSASSA-PKCS1-v1_5 with SHA-256.</summary>
        public const string RS256 = "RS256";

        /// <summary>RSASSA-PSS with SHA-256.</summary>
        public const string PS256 = "PS256";

        internal const int MinimumRsaKeySize = 2048;

        /// <summary>
        /// Gets every supported algorithm.
        /// </summary>
        public static IReadOnlyList<string> All { get; } = new[] { ES256, ES384, ES512, RS256, PS256 };

        internal static bool IsSupported(string algorithm)
        {
            return All.Contains(algorithm, StringComparer.Ordinal);
        }

        // The JWK curve name of an ECDSA algorithm, or null for RSA.
        internal static string? CurveOf(string algorithm)
        {
            return algorithm switch { ES256 => "P-256", ES384 => "P-384", ES512 => "P-521", _ => null };
        }

        internal static HashAlgorithmName HashOf(string algorithm)
        {
            return algorithm switch { ES384 => HashAlgorithmName.SHA384, ES512 => HashAlgorithmName.SHA512, _ => HashAlgorithmName.SHA256 };
        }

        internal static RSASignaturePadding PaddingOf(string algorithm)
        {
            return algorithm == PS256 ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;
        }

        // The JWK name of a named curve, or null when it is not one the algorithms use.
        internal static string? CurveName(ECCurve curve)
        {
            if (!curve.IsNamed) return null;
            string? id = curve.Oid.Value;
            string? name = curve.Oid.FriendlyName;
            if (id == "1.2.840.10045.3.1.7" || (id == null && (name == "nistP256" || name == "ECDSA_P256"))) return "P-256";
            if (id == "1.3.132.0.34" || (id == null && (name == "nistP384" || name == "ECDSA_P384"))) return "P-384";
            return id == "1.3.132.0.35" || (id == null && (name == "nistP521" || name == "ECDSA_P521")) ? "P-521" : null;
        }
    }
}
