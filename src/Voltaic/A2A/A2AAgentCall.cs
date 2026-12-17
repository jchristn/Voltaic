namespace Voltaic.A2A
{
    /// <summary>
    /// One call after its agent was resolved. The context names the resolved agent.
    /// </summary>
    internal sealed class A2AAgentCall
    {
        internal A2AAgentCall(A2AAgent agent, A2ACallContext context)
        {
            Agent = agent;
            Context = context.With(agent.Id, context.Tenant);
        }

        internal A2AAgent Agent { get; }

        internal A2ACallContext Context { get; }

        internal IA2ATaskStore Store => Agent.TaskStore;

        /// <summary>
        /// The key of a task in this process: task IDs are unique per agent, not per endpoint. Agent IDs may hold any
        /// character, so the ID's length keeps two different pairs from giving the same key.
        /// </summary>
        internal string TaskKey(string taskId)
        {
            return Agent.Id.Length == 0 ? taskId : Agent.Id.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n" + Agent.Id + "\n" + taskId;
        }
    }
}
