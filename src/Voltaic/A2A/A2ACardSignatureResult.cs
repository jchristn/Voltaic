namespace Voltaic.A2A
{
    /// <summary>
    /// How the check of one Agent Card signature went. Immutable.
    /// </summary>
    public sealed class A2ACardSignatureResult
    {
        internal A2ACardSignatureResult(int index, string? keyId, string? algorithm, string? jwksUrl, string? error)
        {
            Index = index;
            KeyId = keyId;
            Algorithm = algorithm;
            JwksUrl = jwksUrl;
            Error = error;
        }

        /// <summary>
        /// Gets the position of the signature in the card's <c>signatures</c>, starting at 0.
        /// </summary>
        public int Index { get; }

        /// <summary>
        /// Gets whether the signature is valid.
        /// </summary>
        public bool IsValid => Error == null;

        /// <summary>
        /// Gets the key ID the signature names, or null when it names none. Proven only when <see cref="IsValid"/> is true.
        /// </summary>
        public string? KeyId { get; }

        /// <summary>
        /// Gets the algorithm the signature names, or null when it names none.
        /// </summary>
        public string? Algorithm { get; }

        /// <summary>
        /// Gets the key set URL the signature names, or null when it names none.
        /// </summary>
        public string? JwksUrl { get; }

        /// <summary>
        /// Gets why the signature was refused, or null when it is valid. The text is for logs and may change.
        /// </summary>
        public string? Error { get; }
    }
}
