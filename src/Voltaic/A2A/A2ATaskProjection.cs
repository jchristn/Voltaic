namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using Voltaic.Core;

    internal static class A2ATaskProjection
    {
        public static AgentTask? Apply(AgentTask? current, StreamResponse response, A2ARequestContext context)
        {
            if (response.Task != null)
            {
                return response.Task.Clone();
            }

            if (response.Message != null)
            {
                return current;
            }

            if (response.StatusUpdate != null)
            {
                AgentTask task = current ?? new AgentTask
                {
                    Id = response.StatusUpdate.TaskId,
                    ContextId = response.StatusUpdate.ContextId,
                    History = new List<Message>(),
                    Artifacts = new List<Artifact>()
                };

                task.Status = response.StatusUpdate.Status;
                task.Metadata = Merge(task.Metadata, response.StatusUpdate.Metadata);
                if (context.Message != null && (task.History == null || !task.History.Any(message => message.MessageId == context.Message.MessageId)))
                {
                    task.History ??= new List<Message>();
                    task.History.Add(context.Message);
                }

                if (response.StatusUpdate.Status.Message != null)
                {
                    task.History ??= new List<Message>();
                    task.History.Add(response.StatusUpdate.Status.Message);
                }

                return task;
            }

            if (response.ArtifactUpdate != null)
            {
                TaskArtifactUpdateEvent update = response.ArtifactUpdate;
                AgentTask task = current ?? new AgentTask
                {
                    Id = update.TaskId,
                    ContextId = update.ContextId,
                    Status = new TaskStatus { State = TaskState.Working, Timestamp = DateTimeOffset.UtcNow },
                    History = new List<Message>(),
                    Artifacts = new List<Artifact>()
                };

                task.Artifacts ??= new List<Artifact>();
                Artifact? existing = task.Artifacts.FirstOrDefault(artifact => artifact.ArtifactId == update.Artifact.ArtifactId);
                if (existing != null && update.Append)
                {
                    existing.Parts.AddRange(update.Artifact.Parts);
                    existing.Metadata = Merge(existing.Metadata, update.Artifact.Metadata);
                }
                else
                {
                    task.Artifacts.RemoveAll(artifact => artifact.ArtifactId == update.Artifact.ArtifactId);
                    task.Artifacts.Add(update.Artifact);
                }

                task.Metadata = Merge(task.Metadata, update.Metadata);
                return task;
            }

            return current;
        }

        private static Dictionary<string, object?>? Merge(Dictionary<string, object?>? left, Dictionary<string, object?>? right)
        {
            if (right == null || right.Count == 0)
            {
                return left;
            }

            Dictionary<string, object?> merged = left != null
                ? new Dictionary<string, object?>(left, StringComparer.Ordinal)
                : new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object?> item in right)
            {
                merged[item.Key] = item.Value;
            }

            return merged;
        }
    }
}
