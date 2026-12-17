namespace Test.Shared
{
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.A2A;

    /// <summary>
    /// Picks the agent whose ID is the request's tenant, and counts how often it is asked.
    /// </summary>
    internal sealed class TenantResolver : IA2AAgentResolver
    {
        private readonly A2AAgent[] _Agents;
        private int _Calls;

        public TenantResolver(params A2AAgent[] agents)
        {
            _Agents = agents;
        }

        public int Calls => Volatile.Read(ref _Calls);

        public Task<A2AAgent?> ResolveAsync(A2ACallContext context, CancellationToken token = default)
        {
            Interlocked.Increment(ref _Calls);
            return Task.FromResult(_Agents.FirstOrDefault(agent => agent.Id == context.Tenant));
        }
    }
}
