namespace Voltaic.A2A
{
    using System;
    using System.Threading;

    /// <summary>
    /// The turn one caller holds on a task; disposing it lets the next waiting caller in. See <see cref="A2ATaskGates"/>.
    /// </summary>
    internal sealed class A2ATaskGate : IDisposable
    {
        private readonly A2ATaskGates _Owner;

        internal A2ATaskGate(A2ATaskGates owner, string taskId)
        {
            _Owner = owner;
            TaskId = taskId;
        }

        internal string TaskId { get; }

        internal SemaphoreSlim Semaphore { get; } = new SemaphoreSlim(1, 1);

        /// <summary>
        /// How many callers hold or wait for the gate. Guarded by the owner's lock.
        /// </summary>
        internal int Users { get; set; }

        /// <summary>
        /// Ends the turn. Call exactly once per acquired turn.
        /// </summary>
        public void Dispose()
        {
            Semaphore.Release();
            _Owner.Leave(this);
        }
    }
}
