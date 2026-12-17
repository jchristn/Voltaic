namespace Sample.A2AAspNetCore
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.A2A;

    /// <summary>
    /// Answers a message with its text after a transformation.
    /// </summary>
    internal sealed class TextAgent : IA2AAgentHandler
    {
        private readonly Func<string, string> _Transform;

        public TextAgent(Func<string, string> transform)
        {
            _Transform = transform;
        }

        public async Task ExecuteAsync(A2ARequestContext context, A2AAgentEventQueue eventQueue, CancellationToken token)
        {
            A2ATaskUpdater updater = new A2ATaskUpdater(eventQueue, context.TaskId, context.ContextId);
            await updater.StartAsync(token: token).ConfigureAwait(false);
            string text = context.Message.Parts.Count > 0 ? context.Message.Parts[0].Text ?? String.Empty : String.Empty;
            await updater.AddArtifactAsync(new Artifact { ArtifactId = "result", Parts = new List<Part> { Part.FromText(_Transform(text)) } }, token: token).ConfigureAwait(false);
            await updater.CompleteAsync(token: token).ConfigureAwait(false);
        }
    }
}
