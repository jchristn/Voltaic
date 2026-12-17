namespace Voltaic.A2A
{
    using System;

    /// <summary>
    /// An Agent Card as <see cref="A2ACardResolver.FetchAgentCardAsync"/> got it. Pass it to the next fetch to save the download
    /// when nothing changed. Immutable, as long as <see cref="Card"/> is not changed.
    /// </summary>
    public sealed class A2ACardFetchResult
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="A2ACardFetchResult"/> class, for example from a cache on disk.
        /// </summary>
        /// <param name="card">The parsed card. Must not be null.</param>
        /// <param name="json">The JSON as it was received. Must not be null.</param>
        /// <param name="etag">The <c>ETag</c> header, or null.</param>
        /// <param name="expiresAt">When the card should be asked for again, or null when the server did not say.</param>
        /// <param name="isNotModified">Whether the server confirmed an earlier result. Default is false.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="card"/> or <paramref name="json"/> is null.</exception>
        public A2ACardFetchResult(AgentCard card, string json, string? etag, DateTimeOffset? expiresAt, bool isNotModified = false)
        {
            Card = card ?? throw new ArgumentNullException(nameof(card));
            Json = json ?? throw new ArgumentNullException(nameof(json));
            ETag = etag;
            ExpiresAt = expiresAt;
            IsNotModified = isNotModified;
        }

        /// <summary>
        /// Gets the parsed card.
        /// </summary>
        public AgentCard Card { get; }

        /// <summary>
        /// Gets the JSON as it was received. Verify signatures against this: parsing drops fields Voltaic does not know.
        /// </summary>
        public string Json { get; }

        /// <summary>
        /// Gets the <c>ETag</c> the server sent, or null.
        /// </summary>
        public string? ETag { get; }

        /// <summary>
        /// Gets until when the card may be used without asking again, from <c>Cache-Control</c> or <c>Expires</c>. Null when the
        /// server did not say. In the past when the server asks for a check every time.
        /// </summary>
        public DateTimeOffset? ExpiresAt { get; }

        /// <summary>
        /// Gets whether the server answered that the card has not changed since the previous result. <see cref="Card"/> and
        /// <see cref="Json"/> are then the previous ones.
        /// </summary>
        public bool IsNotModified { get; }
    }
}
