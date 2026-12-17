namespace Voltaic.A2A
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Serves one agent. A call that names a different agent finds none.
    /// </summary>
    internal sealed class A2ASingleAgentResolver : IA2AAgentResolver
    {
        private readonly Task<A2AAgent?> _Found;
        private readonly Task<A2AAgent?> _NotFound = Task.FromResult<A2AAgent?>(null);

        internal A2ASingleAgentResolver(A2AAgent agent)
        {
            Agent = agent ?? throw new ArgumentNullException(nameof(agent));
            _Found = Task.FromResult<A2AAgent?>(agent);
        }

        internal A2AAgent Agent { get; }

        public Task<A2AAgent?> ResolveAsync(A2ACallContext context, CancellationToken token = default)
        {
            return context.AgentId.Length == 0 || StringComparer.Ordinal.Equals(context.AgentId, Agent.Id) ? _Found : _NotFound;
        }
    }
}
