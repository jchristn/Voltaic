namespace Voltaic.A2A
{
    using System;

    /// <summary>
    /// One agent an <see cref="A2AEndpoint"/> serves: its card, its handler, and where its state is kept. Configure it before
    /// it is served; the properties are not synchronized against calls in progress.
    /// </summary>
    public sealed class A2AAgent
    {
        private AgentCard _Card;
        private IA2ATaskStore _TaskStore;
        private IA2APushConfigStore _PushConfigStore;

        /// <summary>
        /// Initializes a new instance of the <see cref="A2AAgent"/> class.
        /// </summary>
        /// <param name="id">The agent's ID, unique among the agents of one endpoint. An empty string suits an endpoint with one agent. Must not be null.</param>
        /// <param name="card">The public Agent Card. Must not be null. Voltaic serves it as given and never derives a URL from a request, so its interfaces must carry the public URLs.</param>
        /// <param name="handler">The agent handler. Null (the default) means messages fail with <see cref="A2AErrorCode.InternalError"/> until <see cref="Handler"/> is set.</param>
        /// <param name="taskStore">The task store. Null (the default) uses a new <see cref="InMemoryA2ATaskStore"/>. Agents may share a store that reads <see cref="A2ACallContext.AgentId"/>.</param>
        /// <param name="pushConfigStore">The push notification configuration store. Null (the default) uses a new <see cref="InMemoryA2APushConfigStore"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="id"/> or <paramref name="card"/> is null.</exception>
        public A2AAgent(string id, AgentCard card, IA2AAgentHandler? handler = null, IA2ATaskStore? taskStore = null, IA2APushConfigStore? pushConfigStore = null)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            _Card = card ?? throw new ArgumentNullException(nameof(card));
            Handler = handler;
            _TaskStore = taskStore ?? new InMemoryA2ATaskStore();
            _PushConfigStore = pushConfigStore ?? new InMemoryA2APushConfigStore();
        }

        /// <summary>
        /// Gets the agent's ID. Tasks, subscriptions, and deliveries are kept apart by it.
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// Gets or sets the public Agent Card. Its capabilities also decide what the endpoint allows (streaming, push
        /// notifications, the extended card).
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when set to null.</exception>
        public AgentCard Card
        {
            get => _Card;
            set => _Card = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>
        /// Gets or sets the extended Agent Card, returned when <see cref="Card"/> advertises
        /// <c>capabilities.extendedAgentCard</c>. Default is null. <see cref="ExtendedCardSelector"/> takes precedence.
        /// </summary>
        public AgentCard? ExtendedCard { get; set; }

        /// <summary>
        /// Gets or sets a function that chooses the extended Agent Card for a caller. When it returns null the caller gets
        /// <see cref="A2AErrorCode.ExtendedAgentCardNotConfigured"/>. Default is null, which uses <see cref="ExtendedCard"/>.
        /// </summary>
        public Func<A2ACallContext, AgentCard?>? ExtendedCardSelector { get; set; }

        /// <summary>
        /// Gets or sets the handler that processes messages. Default is null. Requests in progress keep the handler they
        /// started with.
        /// </summary>
        public IA2AAgentHandler? Handler { get; set; }

        /// <summary>
        /// Gets or sets the task store. Never null; setting null restores a new <see cref="InMemoryA2ATaskStore"/>.
        /// </summary>
        public IA2ATaskStore TaskStore
        {
            get => _TaskStore;
            set => _TaskStore = value ?? new InMemoryA2ATaskStore();
        }

        /// <summary>
        /// Gets or sets the store for push notification configurations. Never null; setting null restores a new
        /// <see cref="InMemoryA2APushConfigStore"/>.
        /// </summary>
        public IA2APushConfigStore PushConfigStore
        {
            get => _PushConfigStore;
            set => _PushConfigStore = value ?? new InMemoryA2APushConfigStore();
        }
    }
}
