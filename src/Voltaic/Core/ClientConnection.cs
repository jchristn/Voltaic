namespace Voltaic.Core
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Represents a connected client with its associated resources and metadata.
    /// Supports multiple connection types: TCP, WebSocket, HTTP, and Stdio.
    /// </summary>
    public class ClientConnection : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Gets the type of client connection.
        /// </summary>
        public ClientConnectionTypeEnum Type { get; }

        /// <summary>
        /// Gets the unique identifier or session ID for this client connection.
        /// </summary>
        public string SessionId { get; }

        /// <summary>
        /// Gets or sets the authenticated caller that opened this connection, or null when the server has no
        /// authentication handler (or the connection is not authenticated).
        /// <see cref="Voltaic.Mcp.McpWebsocketsServer"/> sets it from the upgrade request's
        /// <see cref="AuthenticationResult"/> and makes it the ambient <see cref="RpcCallContext.Current"/> for
        /// every request on the socket. <see cref="Voltaic.Mcp.McpHttpServer"/> sets it when a session is
        /// created and rejects later requests on that session from a different principal.
        /// </summary>
        public RpcCallContext? Caller { get; set; }

        /// <summary>
        /// Gets the timestamp of the last activity on this connection.
        /// Updated when notifications are enqueued or dequeued.
        /// </summary>
        public DateTime LastActivity { get; private set; }

        /// <summary>
        /// Gets or sets the maximum number of notifications that can be queued.
        /// When the limit is reached, oldest notifications are discarded.
        /// Default is 100 notifications. Minimum is 1.
        /// </summary>
        public int MaxQueueSize
        {
            get => _MaxQueueSize;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(value), "Max queue size must be at least 1");
                _MaxQueueSize = value;
            }
        }

        /// <summary>
        /// Gets the underlying TCP client.
        /// Only applicable for TCP connection types.
        /// </summary>
        public TcpClient? TcpClient { get; }

        /// <summary>
        /// Gets the client's address for a TCP connection: the source address from a PROXY protocol header when the
        /// connection started with one from a trusted proxy (see <see cref="JsonRpcServer.ProxyProtocol"/>), otherwise
        /// the socket's peer address. Null for other connection types.
        /// </summary>
        public IPEndPoint? RemoteEndPoint { get; internal set; }

        /// <summary>
        /// Gets the PROXY protocol header the TCP connection started with, or null for a direct client.
        /// </summary>
        public ProxyProtocolHeader? ProxyHeader { get; internal set; }

        /// <summary>
        /// Gets the network stream for reading and writing data.
        /// Only applicable for TCP connection types.
        /// </summary>
        public NetworkStream? Stream { get; }

        /// <summary>
        /// Gets the underlying WebSocket instance.
        /// Only applicable for WebSocket connection types.
        /// </summary>
        public WebSocket? WebSocket { get; }

        /// <summary>
        /// Gets the cancellation token source for this connection.
        /// </summary>
        public CancellationTokenSource? TokenSource { get; }

        #endregion Public-Members

        #region Private-Members

        private readonly ConcurrentQueue<JsonRpcRequest> _Queue;
        private readonly SemaphoreSlim _Semaphore;
        private readonly SemaphoreSlim _WriteLock = new SemaphoreSlim(1, 1);
        private int _MaxQueueSize = 100;
        private bool _IsDisposed = false;

        /// <summary>
        /// Gets the lock that serializes writes to this connection, so concurrent responses never interleave.
        /// </summary>
        internal SemaphoreSlim WriteLock => _WriteLock;

        /// <summary>
        /// Gets or sets whether this TCP connection uses newline-delimited framing instead of Content-Length framing.
        /// </summary>
        internal bool NewlineFraming { get; set; }

        /// <summary>
        /// Gets or sets protocol state a server keeps for this connection (for example the MCP session state).
        /// </summary>
        internal object? ProtocolState { get; set; }

        /// <summary>
        /// Gets or sets the <see cref="System.Diagnostics.Stopwatch"/> timestamp at which telemetry counted this connection
        /// or session as opened, or 0 when it was not counted.
        /// </summary>
        internal long TelemetryStart { get; set; }

        #endregion Private-Members

        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ClientConnection"/> class for TCP connections.
        /// </summary>
        /// <param name="sessionId">The unique identifier for this client.</param>
        /// <param name="tcpClient">The TCP client connection.</param>
        /// <exception cref="ArgumentNullException">Thrown when sessionId is null or empty, or tcpClient is null.</exception>
        public ClientConnection(string sessionId, TcpClient tcpClient)
        {
            if (String.IsNullOrEmpty(sessionId)) throw new ArgumentNullException(nameof(sessionId));
            if (tcpClient == null) throw new ArgumentNullException(nameof(tcpClient));

            Type = ClientConnectionTypeEnum.Tcp;
            SessionId = sessionId;
            TcpClient = tcpClient;
            RemoteEndPoint = tcpClient.Client?.RemoteEndPoint as IPEndPoint;
            Stream = tcpClient.GetStream();
            LastActivity = DateTime.UtcNow;
            _Queue = new ConcurrentQueue<JsonRpcRequest>();
            _Semaphore = new SemaphoreSlim(0);
            TokenSource = null;
            WebSocket = null;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ClientConnection"/> class for WebSocket connections.
        /// </summary>
        /// <param name="sessionId">The unique identifier for this connection.</param>
        /// <param name="webSocket">The WebSocket instance.</param>
        /// <exception cref="ArgumentNullException">Thrown when sessionId is null or empty, or webSocket is null.</exception>
        public ClientConnection(string sessionId, WebSocket webSocket)
        {
            if (String.IsNullOrEmpty(sessionId)) throw new ArgumentNullException(nameof(sessionId));
            if (webSocket == null) throw new ArgumentNullException(nameof(webSocket));

            Type = ClientConnectionTypeEnum.Websockets;
            SessionId = sessionId;
            WebSocket = webSocket;
            TokenSource = new CancellationTokenSource();
            LastActivity = DateTime.UtcNow;
            _Queue = new ConcurrentQueue<JsonRpcRequest>();
            _Semaphore = new SemaphoreSlim(0);
            TcpClient = null;
            Stream = null;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ClientConnection"/> class for HTTP sessions.
        /// </summary>
        /// <param name="sessionId">The unique identifier for this session.</param>
        /// <exception cref="ArgumentNullException">Thrown when sessionId is null or empty.</exception>
        public ClientConnection(string sessionId)
        {
            if (String.IsNullOrEmpty(sessionId)) throw new ArgumentNullException(nameof(sessionId));

            Type = ClientConnectionTypeEnum.Http;
            SessionId = sessionId;
            LastActivity = DateTime.UtcNow;
            _Queue = new ConcurrentQueue<JsonRpcRequest>();
            _Semaphore = new SemaphoreSlim(0);
            TcpClient = null;
            Stream = null;
            WebSocket = null;
            TokenSource = null;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ClientConnection"/> class with a specified connection type.
        /// </summary>
        /// <param name="sessionId">The unique identifier for this connection.</param>
        /// <param name="type">The type of connection.</param>
        /// <exception cref="ArgumentNullException">Thrown when sessionId is null or empty.</exception>
        public ClientConnection(string sessionId, ClientConnectionTypeEnum type)
        {
            if (String.IsNullOrEmpty(sessionId)) throw new ArgumentNullException(nameof(sessionId));

            Type = type;
            SessionId = sessionId;
            LastActivity = DateTime.UtcNow;
            _Queue = new ConcurrentQueue<JsonRpcRequest>();
            _Semaphore = new SemaphoreSlim(0);
            TcpClient = null;
            Stream = null;
            WebSocket = null;
            TokenSource = null;
        }

        #endregion Constructors-and-Factories

        #region Public-Methods

        /// <summary>
        /// Enqueues a notification into the queue.
        /// If the queue is at maximum capacity, the oldest notification will be discarded.
        /// </summary>
        /// <param name="notification">The notification to enqueue.</param>
        /// <exception cref="ArgumentNullException">Thrown when notification is null.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the connection has been disposed.</exception>
        public void Enqueue(JsonRpcRequest notification)
        {
            if (_IsDisposed) throw new ObjectDisposedException(nameof(ClientConnection));
            if (notification == null) throw new ArgumentNullException(nameof(notification));

            // Queueing a server notification is not client activity; delivering it to a client stream is.
            _Queue.Enqueue(notification);
            VoltaicInstruments.QueueChanged(Type, 1);

            // Enforce max queue size
            while (_Queue.Count > _MaxQueueSize)
            {
                if (_Queue.TryDequeue(out JsonRpcRequest? _))
                {
                    VoltaicInstruments.QueueChanged(Type, -1);
                    VoltaicInstruments.QueueDropped(Type);
                }
            }

            _Semaphore.Release();
        }

        /// <summary>
        /// Asynchronously waits for and dequeues a notification from the queue.
        /// This method will block until a notification is available or the cancellation token is triggered.
        /// </summary>
        /// <param name="token">Cancellation token for the operation.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains the dequeued notification, or null if the connection is disposed or no item is available after the wait completes.</returns>
        /// <exception cref="OperationCanceledException">Thrown when the cancellation token is triggered before a notification is available.</exception>
        public async Task<JsonRpcRequest?> DequeueAsync(CancellationToken token = default)
        {
            if (_IsDisposed) return null;

            await _Semaphore.WaitAsync(token).ConfigureAwait(false);
            if (_Queue.TryDequeue(out JsonRpcRequest? notification))
            {
                VoltaicInstruments.QueueChanged(Type, -1);
                LastActivity = DateTime.UtcNow;
                return notification;
            }
            return null;
        }

        /// <summary>
        /// Records activity on this connection by setting <see cref="LastActivity"/> to the current UTC time.
        /// HTTP servers call this for every request a session sends, so a session that is in use is not
        /// expired by idle-session cleanup. Safe to call from multiple threads and after disposal.
        /// </summary>
        public void MarkActivity()
        {
            LastActivity = DateTime.UtcNow;
        }

        /// <summary>
        /// Gets all notifications currently in the queue and clears it.
        /// </summary>
        /// <returns>A list of all notifications that were in the queue.</returns>
        public List<JsonRpcRequest> DequeueAll()
        {
            List<JsonRpcRequest> notifications = new List<JsonRpcRequest>();

            while (_Queue.TryDequeue(out JsonRpcRequest? notification))
            {
                notifications.Add(notification);
            }

            if (!_IsDisposed) VoltaicInstruments.QueueChanged(Type, -notifications.Count);

            LastActivity = DateTime.UtcNow;
            return notifications;
        }

        /// <summary>
        /// Gets the number of notifications currently in the queue.
        /// </summary>
        /// <returns>The number of notifications in the queue.</returns>
        public int Count()
        {
            return _Queue.Count;
        }

        /// <summary>
        /// Releases all resources used by the <see cref="ClientConnection"/>.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases the unmanaged resources used by the <see cref="ClientConnection"/> and optionally releases the managed resources.
        /// </summary>
        /// <param name="disposing">True to release both managed and unmanaged resources; false to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_IsDisposed)
            {
                _IsDisposed = true;

                // Undelivered notifications no longer count as queued.
                VoltaicInstruments.QueueChanged(Type, -_Queue.Count);

                if (disposing)
                {
                    // Cancel any pending operations
                    TokenSource?.Cancel();
                    TokenSource?.Dispose();

                    // Dispose connection-specific resources
                    Stream?.Dispose();
                    TcpClient?.Dispose();
                    WebSocket?.Dispose();

                    // Wake a reader waiting for a notification so it sees the connection closed (DequeueAsync returns
                    // null). The semaphore is not disposed: a waiter that is being cancelled at the same moment could
                    // otherwise never complete. It holds no unmanaged handle, so nothing leaks.
                    try
                    {
                        _Semaphore.Release();
                    }
                    catch (SemaphoreFullException)
                    {
                    }
                }
            }
        }

        #endregion Public-Methods
    }
}

