namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One asynchronous gate per task, so that reading, changing, saving, and announcing a task happen as one step and
    /// every subscriber sees events in the order they were saved. A gate exists only while a caller holds or waits for it.
    /// Never hold one while agent code runs: agent code may call back into the server for the same task. Thread-safe.
    /// </summary>
    internal sealed class A2ATaskGates
    {
        private readonly object _Lock = new object();
        private readonly Dictionary<string, A2ATaskGate> _Gates = new Dictionary<string, A2ATaskGate>(StringComparer.Ordinal);

        /// <summary>
        /// Gets how many tasks currently have a gate.
        /// </summary>
        internal int Count
        {
            get
            {
                lock (_Lock) return _Gates.Count;
            }
        }

        /// <summary>
        /// Waits for the task's turn. Dispose the result to end it.
        /// </summary>
        internal async Task<A2ATaskGate> AcquireAsync(string taskId, CancellationToken token)
        {
            A2ATaskGate? gate;
            lock (_Lock)
            {
                if (!_Gates.TryGetValue(taskId, out gate))
                {
                    gate = new A2ATaskGate(this, taskId);
                    _Gates[taskId] = gate;
                }

                gate.Users++;
            }

            try
            {
                await gate.Semaphore.WaitAsync(token).ConfigureAwait(false);
                return gate;
            }
            catch
            {
                Leave(gate);
                throw;
            }
        }

        internal void Leave(A2ATaskGate gate)
        {
            lock (_Lock)
            {
                gate.Users--;
                if (gate.Users == 0) _Gates.Remove(gate.TaskId);
            }
        }
    }
}
