namespace Voltaic.A2A
{
    using System;

    /// <summary>
    /// Which key an Agent Card signature says it was made with. Everything here comes from the card, so it is unproven.
    /// Immutable.
    /// </summary>
    public sealed class A2ACardKeyRequest
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="A2ACardKeyRequest"/> class.
        /// </summary>
        /// <param name="keyId">The key ID (<c>kid</c>). Must not be null.</param>
        /// <param name="algorithm">The algorithm (<c>alg</c>). Must not be null.</param>
        /// <param name="jwksUrl">The key set URL (<c>jku</c>), or null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="keyId"/> or <paramref name="algorithm"/> is null.</exception>
        public A2ACardKeyRequest(string keyId, string algorithm, string? jwksUrl = null)
        {
            KeyId = keyId ?? throw new ArgumentNullException(nameof(keyId));
            Algorithm = algorithm ?? throw new ArgumentNullException(nameof(algorithm));
            JwksUrl = jwksUrl;
        }

        /// <summary>
        /// Gets the key ID.
        /// </summary>
        public string KeyId { get; }

        /// <summary>
        /// Gets the algorithm, one the verifier allows.
        /// </summary>
        public string Algorithm { get; }

        /// <summary>
        /// Gets the URL of the key set, or null when the signature names none.
        /// </summary>
        public string? JwksUrl { get; }
    }
}
