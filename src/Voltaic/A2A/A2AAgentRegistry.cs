namespace Voltaic.A2A
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Finds agents by <see cref="A2ACallContext.AgentId"/>. Agents may be added and removed while the endpoint serves
    /// requests. IDs are compared exactly, including case. Thread-safe.
    /// </summary>
    public sealed class A2AAgentRegistry : IA2AAgentResolver
    {
        private readonly ConcurrentDictionary<string, A2AAgent> _Agents = new ConcurrentDictionary<string, A2AAgent>(StringComparer.Ordinal);

        /// <summary>
        /// Gets the registered agents, ordered by ID. The list is a copy.
        /// </summary>
        public IReadOnlyList<A2AAgent> Agents => _Agents.Values.OrderBy(agent => agent.Id, StringComparer.Ordinal).ToList();

        /// <summary>
        /// Adds an agent. An agent with an empty ID answers calls that name no agent.
        /// </summary>
        /// <param name="agent">The agent. Must not be null.</param>
        /// <returns>This registry, so calls can be chained.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="agent"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when an agent with the same ID is already registered.</exception>
        public A2AAgentRegistry Add(A2AAgent agent)
        {
            if (agent == null) throw new ArgumentNullException(nameof(agent));
            if (!_Agents.TryAdd(agent.Id, agent)) throw new ArgumentException($"An agent with the ID '{agent.Id}' is already registered.", nameof(agent));
            return this;
        }

        /// <summary>
        /// Removes an agent. New calls to it get "not found"; calls in progress finish.
        /// </summary>
        /// <param name="id">The agent's ID. Must not be null.</param>
        /// <returns>True when the agent was registered.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="id"/> is null.</exception>
        public bool Remove(string id)
        {
            return _Agents.TryRemove(id, out A2AAgent? _);
        }

        /// <summary>
        /// Returns the agent whose ID is <see cref="A2ACallContext.AgentId"/>, or null.
        /// </summary>
        /// <param name="context">The call. Must not be null.</param>
        /// <param name="token">Cancellation token for the request (not observed; the lookup is synchronous).</param>
        /// <returns>The agent, or null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
        public Task<A2AAgent?> ResolveAsync(A2ACallContext context, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return Task.FromResult(_Agents.TryGetValue(context.AgentId, out A2AAgent? agent) ? agent : null);
        }
    }
}
