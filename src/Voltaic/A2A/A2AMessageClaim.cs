namespace Voltaic.A2A
{
    using System;
    using System.Threading.Tasks;

    /// <summary>
    /// A message this process is handling under <see cref="A2AEndpoint.DeduplicateMessages"/>, from its claim until its handler
    /// is done.
    /// </summary>
    internal sealed class A2AMessageClaim
    {
        private readonly TaskCompletionSource<bool> _Settled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        internal A2AMessageClaim(string key, string messageId, string taskId)
        {
            Key = key;
            MessageId = messageId;
            TaskId = taskId;
        }

        internal string Key { get; }

        internal string MessageId { get; }

        internal string TaskId { get; }

        /// <summary>
        /// Whether anything was saved for the message, after which a repeat has a task to return.
        /// </summary>
        internal bool IsSaved { get; private set; }

        /// <summary>
        /// Completes when something was saved or the handler is done, whichever is first.
        /// </summary>
        internal Task Settled => _Settled.Task;

        internal void MarkSaved()
        {
            IsSaved = true;
            _Settled.TrySetResult(true);
        }

        internal void MarkDone()
        {
            _Settled.TrySetResult(true);
        }
    }
}
