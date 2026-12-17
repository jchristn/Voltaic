namespace Voltaic.A2A
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A fixed set of trusted public keys, looked up by key ID. It ignores the key set URL a signature names. Keys may be
    /// replaced and removed while it is used. Thread-safe.
    /// </summary>
    public sealed class A2ATrustedCardKeys : IA2ACardKeyResolver
    {
        private readonly ConcurrentDictionary<string, A2AJsonWebKey> _Keys = new ConcurrentDictionary<string, A2AJsonWebKey>(StringComparer.Ordinal);

        /// <summary>
        /// Initializes a new instance of the <see cref="A2ATrustedCardKeys"/> class.
        /// </summary>
        /// <param name="keys">The keys. Each needs a <see cref="A2AJsonWebKey.KeyId"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="keys"/> or a key is null.</exception>
        /// <exception cref="ArgumentException">Thrown when a key has no ID.</exception>
        public A2ATrustedCardKeys(params A2AJsonWebKey[] keys)
        {
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            foreach (A2AJsonWebKey key in keys) Add(key);
        }

        /// <summary>
        /// Adds a key, replacing one with the same ID.
        /// </summary>
        /// <param name="key">The key. Must not be null.</param>
        /// <returns>This set, so calls can be chained.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the key has no ID.</exception>
        public A2ATrustedCardKeys Add(A2AJsonWebKey key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (String.IsNullOrEmpty(key.KeyId)) throw new ArgumentException("A trusted key needs a key ID.", nameof(key));
            _Keys[key.KeyId] = key;
            return this;
        }

        /// <summary>
        /// Removes a key, for example one that was revoked.
        /// </summary>
        /// <param name="keyId">The key ID. Must not be null.</param>
        /// <returns>True when the key was there.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="keyId"/> is null.</exception>
        public bool Remove(string keyId)
        {
            return _Keys.TryRemove(keyId, out A2AJsonWebKey? _);
        }

        /// <summary>
        /// Returns the key with the requested ID, or null.
        /// </summary>
        /// <param name="request">What the signature says about its key. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the lookup is synchronous).</param>
        /// <returns>The key, or null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="request"/> is null.</exception>
        public Task<A2AJsonWebKey?> ResolveAsync(A2ACardKeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Task.FromResult(_Keys.TryGetValue(request.KeyId, out A2AJsonWebKey? key) ? key : null);
        }
    }
}
