namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The result of verifying an Agent Card. Immutable.
    /// </summary>
    public sealed class A2ACardVerificationResult
    {
        internal A2ACardVerificationResult(IReadOnlyList<A2ACardSignatureResult> signatures, string? error)
        {
            Signatures = signatures;
            ValidSignature = signatures.FirstOrDefault(signature => signature.IsValid);
            Error = ValidSignature != null ? null : error ?? (signatures.Count == 0 ? "The card has no signatures." : "No signature is valid.");
        }

        /// <summary>
        /// Gets whether at least one signature is valid, made with a key the resolver trusts.
        /// </summary>
        public bool IsValid => ValidSignature != null;

        /// <summary>
        /// Gets the first valid signature, or null when there is none.
        /// </summary>
        public A2ACardSignatureResult? ValidSignature { get; }

        /// <summary>
        /// Gets the result of each signature that was checked, in the card's order.
        /// </summary>
        public IReadOnlyList<A2ACardSignatureResult> Signatures { get; }

        /// <summary>
        /// Gets why the card is not verified, or null when it is. <see cref="Signatures"/> has the detail.
        /// </summary>
        public string? Error { get; }
    }
}
