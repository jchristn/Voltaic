namespace Voltaic.A2A
{
    using System;
    using System.Threading;

    /// <summary>
    /// The key set of one URL in <see cref="A2AJwksCardKeyResolver"/>. Guarded by <see cref="Gate"/>.
    /// </summary>
    internal sealed class A2ACachedKeySet
    {
        internal SemaphoreSlim Gate { get; } = new SemaphoreSlim(1, 1);

        internal A2AJsonWebKeySet? Keys { get; set; }

        internal DateTimeOffset FetchedAt { get; set; } = DateTimeOffset.MinValue;

        // The last attempt, successful or not, so that a failing URL is not asked again at once.
        internal DateTimeOffset TriedAt { get; set; } = DateTimeOffset.MinValue;
    }
}
