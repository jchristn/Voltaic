namespace Voltaic.A2A
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Finds the public key for an Agent Card signature. This decides whom you trust: a valid signature shows that the holder
    /// of the key signed the card, so return only keys you know belong to a party you trust. Implementations must be
    /// thread-safe. <see cref="A2ATrustedCardKeys"/> and <see cref="A2AJwksCardKeyResolver"/> are ready-made.
    /// </summary>
    public interface IA2ACardKeyResolver
    {
        /// <summary>
        /// Returns the key for a signature.
        /// </summary>
        /// <param name="request">What the signature says about its key.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The key, or null when no trusted key matches. An exception fails this signature only.</returns>
        Task<A2AJsonWebKey?> ResolveAsync(A2ACardKeyRequest request, CancellationToken token = default);
    }
}
