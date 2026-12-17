namespace Voltaic.A2A
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An in-memory, thread-safe <see cref="IA2APushConfigStore"/> that keeps agents apart. Contents, including webhook
    /// credentials, stay in memory and are lost when the process exits.
    /// </summary>
    public sealed class InMemoryA2APushConfigStore : IA2APushConfigStore
    {
        private static readonly Task<IReadOnlyList<TaskPushNotificationConfig>> _None = Task.FromResult<IReadOnlyList<TaskPushNotificationConfig>>(Array.Empty<TaskPushNotificationConfig>());
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, TaskPushNotificationConfig>> _Configs = new ConcurrentDictionary<string, ConcurrentDictionary<string, TaskPushNotificationConfig>>(StringComparer.Ordinal);

        /// <summary>
        /// Creates or replaces a configuration.
        /// </summary>
        /// <param name="config">The configuration. Must not be null.</param>
        /// <param name="context">The call. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="config"/> or <paramref name="context"/> is null.</exception>
        public Task SaveAsync(TaskPushNotificationConfig config, A2ACallContext context, CancellationToken token = default)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            _Configs.GetOrAdd(Key(config.TaskId, context), _ => new ConcurrentDictionary<string, TaskPushNotificationConfig>(StringComparer.Ordinal))[config.Id] = config;
            return Task.CompletedTask;
        }

        /// <summary>
        /// Gets one configuration of a task.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="configId">The configuration ID. Must not be null.</param>
        /// <param name="context">The call. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>The configuration, or null when there is none.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public Task<TaskPushNotificationConfig?> GetAsync(string taskId, string configId, A2ACallContext context, CancellationToken token = default)
        {
            return Task.FromResult(
                _Configs.TryGetValue(Key(taskId, context), out ConcurrentDictionary<string, TaskPushNotificationConfig>? configs) && configs.TryGetValue(configId, out TaskPushNotificationConfig? config)
                    ? config
                    : null);
        }

        /// <summary>
        /// Lists a task's configurations, ordered by ID.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="context">The call. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>The configurations; empty when there are none.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="taskId"/> or <paramref name="context"/> is null.</exception>
        public Task<IReadOnlyList<TaskPushNotificationConfig>> ListAsync(string taskId, A2ACallContext context, CancellationToken token = default)
        {
            if (!_Configs.TryGetValue(Key(taskId, context), out ConcurrentDictionary<string, TaskPushNotificationConfig>? configs) || configs.IsEmpty) return _None;
            return Task.FromResult<IReadOnlyList<TaskPushNotificationConfig>>(configs.Values.OrderBy(config => config.Id, StringComparer.Ordinal).ToList());
        }

        /// <summary>
        /// Deletes a configuration. Deleting one that does not exist has no effect.
        /// </summary>
        /// <param name="taskId">The task ID. Must not be null.</param>
        /// <param name="configId">The configuration ID. Must not be null.</param>
        /// <param name="context">The call. Must not be null.</param>
        /// <param name="token">Cancellation token for the operation (not observed; the operation is synchronous).</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public Task DeleteAsync(string taskId, string configId, A2ACallContext context, CancellationToken token = default)
        {
            if (_Configs.TryGetValue(Key(taskId, context), out ConcurrentDictionary<string, TaskPushNotificationConfig>? configs)) configs.TryRemove(configId, out TaskPushNotificationConfig? _);
            return Task.CompletedTask;
        }

        private static string Key(string taskId, A2ACallContext context)
        {
            if (taskId == null) throw new ArgumentNullException(nameof(taskId));
            if (context == null) throw new ArgumentNullException(nameof(context));
            return context.AgentId.Length.ToString(CultureInfo.InvariantCulture) + ":" + context.AgentId + ":" + taskId;
        }
    }
}
