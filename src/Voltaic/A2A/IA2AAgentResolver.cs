namespace Voltaic.A2A
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Finds the agent a call addresses. An <see cref="A2AEndpoint"/> calls it once per request, after the host authenticated
    /// the caller. Implementations must be thread-safe. <see cref="A2AAgentRegistry"/> is a ready-made implementation.
    /// </summary>
    public interface IA2AAgentResolver
    {
        /// <summary>
        /// Returns the agent for a call.
        /// </summary>
        /// <param name="context">The call: the agent ID and tenant the request named, its headers, and the authenticated caller.</param>
        /// <param name="token">Cancellation token for the request.</param>
        /// <returns>The agent, or null when there is none or the caller may not know about it. Both get the same "not found" answer. Return the same instance for the same agent every time, or instances that share their stores.</returns>
        Task<A2AAgent?> ResolveAsync(A2ACallContext context, CancellationToken token = default);
    }
}
