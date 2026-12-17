namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    /// <summary>
    /// Fetches public keys from the key set URL (<c>jku</c>) that an Agent Card signature names, from origins you list.
    /// Thread-safe.
    /// </summary>
    /// <remarks>
    /// The URL comes from the card, so anyone can sign a card with their own key and point to their own key set. Such a
    /// signature is valid and proves nothing. The origins you list are what you trust: list only origins whose operator may
    /// speak for the agents you accept. URLs must use <c>https</c>. Key sets are cached, and a key that is not in the cached
    /// set causes a new request at most every 30 seconds, so that a rotated key is found.
    /// </remarks>
    public sealed class A2AJwksCardKeyResolver : IA2ACardKeyResolver
    {
        private static readonly TimeSpan _RetryInterval = TimeSpan.FromSeconds(30);
        private readonly HttpClient _HttpClient;
        private readonly HashSet<string> _Origins;
        private readonly Dictionary<string, A2ACachedKeySet> _Cache = new Dictionary<string, A2ACachedKeySet>(StringComparer.Ordinal);
        private TimeSpan _CacheDuration = TimeSpan.FromMinutes(15);
        private int _MaxResponseSize = 256 * 1024;
        private int _TimeoutMs = 10000;
        private int _MaxCachedSets = 100;

        /// <summary>
        /// Initializes a new instance of the <see cref="A2AJwksCardKeyResolver"/> class.
        /// </summary>
        /// <param name="httpClient">The client to fetch with, which the resolver does not dispose. Must not be null. Build it on <see cref="OutboundAddressPolicy.CreateHandler"/>, which also does not follow redirects.</param>
        /// <param name="allowedOrigins">The origins keys may come from, for example <c>https://agents.example.com</c>. Must not be null or empty.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        /// <exception cref="ArgumentException">Thrown when no origin is given or one is not an https origin.</exception>
        public A2AJwksCardKeyResolver(HttpClient httpClient, params string[] allowedOrigins)
        {
            _HttpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            if (allowedOrigins == null) throw new ArgumentNullException(nameof(allowedOrigins));
            if (allowedOrigins.Length == 0) throw new ArgumentException("At least one origin must be allowed.", nameof(allowedOrigins));
            _Origins = new HashSet<string>(StringComparer.Ordinal);
            foreach (string origin in allowedOrigins)
            {
                if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps || uri.PathAndQuery != "/") throw new ArgumentException($"'{origin}' is not an https origin.", nameof(allowedOrigins));
                _Origins.Add(uri.GetLeftPart(UriPartial.Authority));
            }
        }

        /// <summary>
        /// Gets or sets how long a fetched key set is used. A revoked key stays accepted for up to this long. Default is 15
        /// minutes. Minimum is zero, which fetches every time.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is negative.</exception>
        public TimeSpan CacheDuration
        {
            get => _CacheDuration;
            set => _CacheDuration = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), "The cache duration must not be negative.");
        }

        /// <summary>
        /// Gets or sets the largest key set that is read, in bytes. Default is 262144. Minimum is 1024.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 1024.</exception>
        public int MaxResponseSize
        {
            get => _MaxResponseSize;
            set => _MaxResponseSize = value >= 1024 ? value : throw new ArgumentOutOfRangeException(nameof(value), "The maximum response size must be at least 1024 bytes.");
        }

        /// <summary>
        /// Gets or sets how long a fetch may take, in milliseconds. Default is 10000. Minimum is 100.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 100.</exception>
        public int TimeoutMs
        {
            get => _TimeoutMs;
            set => _TimeoutMs = value >= 100 ? value : throw new ArgumentOutOfRangeException(nameof(value), "The timeout must be at least 100 milliseconds.");
        }

        /// <summary>
        /// Gets or sets how many key sets are cached. When it is exceeded the cache is emptied. Default is 100. Minimum is 1.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 1.</exception>
        public int MaxCachedSets
        {
            get => _MaxCachedSets;
            set => _MaxCachedSets = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), "At least one key set must be cached.");
        }

        /// <summary>
        /// Returns the key from the key set the signature names, or null when it names none, its origin is not allowed, or the
        /// set does not have the key.
        /// </summary>
        /// <param name="request">What the signature says about its key. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>The key, or null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="request"/> is null.</exception>
        /// <exception cref="HttpRequestException">Thrown when the key set cannot be fetched, is too large, or was redirected to an origin that is not allowed.</exception>
        /// <exception cref="System.Text.Json.JsonException">Thrown when the response is not a key set.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the fetch times out or <paramref name="token"/> is canceled.</exception>
        public async Task<A2AJsonWebKey?> ResolveAsync(A2ACardKeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (!Uri.TryCreate(request.JwksUrl, UriKind.Absolute, out Uri? url) || !IsAllowed(url)) return null;

            A2ACachedKeySet entry;
            lock (_Cache)
            {
                string cacheKey = url.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);
                if (!_Cache.TryGetValue(cacheKey, out A2ACachedKeySet? cached))
                {
                    if (_Cache.Count >= _MaxCachedSets) _Cache.Clear();
                    cached = new A2ACachedKeySet();
                    _Cache[cacheKey] = cached;
                }

                entry = cached;
            }

            await entry.Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                A2AJsonWebKey? key = now - entry.FetchedAt < _CacheDuration ? Find(entry.Keys, request.KeyId) : null;
                if (key != null) return key;

                bool isFresh = entry.Keys != null && now - entry.FetchedAt < _CacheDuration;
                if (now - entry.TriedAt < _RetryInterval && (isFresh || entry.Keys == null)) return null;
                entry.TriedAt = now;
                entry.Keys = null;
                entry.Keys = await FetchAsync(url, token).ConfigureAwait(false);
                entry.FetchedAt = now;
                return Find(entry.Keys, request.KeyId);
            }
            finally
            {
                entry.Gate.Release();
            }
        }

        private async Task<A2AJsonWebKeySet> FetchAsync(Uri url, CancellationToken token)
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(_TimeoutMs);
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/jwk-set+json, application/json");
            using HttpResponseMessage response = await _HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            // The client may have followed a redirect.
            if (response.RequestMessage?.RequestUri != null && !IsAllowed(response.RequestMessage.RequestUri)) throw new HttpRequestException("The key set was redirected to an origin that is not allowed.");
            byte[] body = await BoundedContent.ReadAsync(response, _MaxResponseSize, timeout.Token).ConfigureAwait(false);
            return A2AJsonWebKeySet.Parse(Encoding.UTF8.GetString(body));
        }

        private bool IsAllowed(Uri url)
        {
            return url.Scheme == Uri.UriSchemeHttps && String.IsNullOrEmpty(url.UserInfo) && _Origins.Contains(url.GetLeftPart(UriPartial.Authority));
        }

        private static A2AJsonWebKey? Find(A2AJsonWebKeySet? keys, string keyId)
        {
            return keys?.Keys.FirstOrDefault(key => StringComparer.Ordinal.Equals(key.KeyId, keyId));
        }
    }
}
