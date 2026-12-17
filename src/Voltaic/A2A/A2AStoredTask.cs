namespace Voltaic.A2A
{
    using System;

    /// <summary>
    /// A task in <see cref="InMemoryA2ATaskStore"/> with its owner, which is kept beside the task and so never reaches a client.
    /// </summary>
    internal sealed class A2AStoredTask
    {
        internal A2AStoredTask(AgentTask task, string agentId, string tenant, string? principal, bool anyAgent)
        {
            Task = task;
            AgentId = agentId;
            Tenant = tenant;
            Principal = principal;
            AnyAgent = anyAgent;
        }

        internal AgentTask Task { get; }

        internal string AgentId { get; }

        internal string Tenant { get; }

        internal string? Principal { get; }

        // Saved by the host without a context, so no agent is known.
        internal bool AnyAgent { get; }

        internal A2AStoredTask With(AgentTask task)
        {
            return new A2AStoredTask(task, AgentId, Tenant, Principal, AnyAgent);
        }

        // A null context is the host using the store directly.
        internal bool IsVisibleTo(A2ACallContext? context, bool scopeToPrincipal)
        {
            if (context == null) return true;
            if (!AnyAgent && !StringComparer.Ordinal.Equals(AgentId, context.AgentId)) return false;
            if (context.IsHost) return true;
            if (!StringComparer.Ordinal.Equals(Tenant, context.Tenant)) return false;
            return !scopeToPrincipal || StringComparer.Ordinal.Equals(Principal, context.Principal);
        }
    }
}
