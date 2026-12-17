namespace Test.Shared
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.A2A;

    /// <summary>
    /// An agent whose behavior is a delegate, so a test decides when each event is written.
    /// </summary>
    internal sealed class ScriptedAgent : IA2AAgentHandler
    {
        private readonly Func<A2ARequestContext, A2AAgentEventQueue, A2ATaskUpdater, CancellationToken, Task> _Execute;

        public ScriptedAgent(Func<A2ARequestContext, A2AAgentEventQueue, A2ATaskUpdater, CancellationToken, Task> execute)
        {
            _Execute = execute ?? throw new ArgumentNullException(nameof(execute));
        }

        public Task ExecuteAsync(A2ARequestContext context, A2AAgentEventQueue eventQueue, CancellationToken token)
        {
            return _Execute(context, eventQueue, new A2ATaskUpdater(eventQueue, context.TaskId, context.ContextId), token);
        }
    }
}
