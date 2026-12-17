namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    /// <summary>
    /// Turns the events of one task into the Server-Sent Events of a response. Reading starts when the instance is created, so
    /// the agent runs in the request's own context and an early error is known before any header is sent.
    /// </summary>
    internal sealed class A2AEventStream : IAsyncDisposable
    {
        private static readonly byte[] _Prelude = Encoding.UTF8.GetBytes(": connected\n\n");
        private readonly CancellationTokenSource _Stop;
        private readonly IAsyncEnumerator<StreamResponse>? _Events;
        private readonly Func<StreamResponse, object> _Wrap;
        private readonly Func<Exception, object>? _OnError;
        private readonly Action<Exception> _Log;
        private readonly VoltaicOperation? _Operation;
        private readonly Exception? _Refused;
        private Task<bool> _Next = Task.FromResult(false);
        private int _IsDisposed;

        /// <summary>
        /// Starts reading <paramref name="source"/>. With <paramref name="onError"/> an error becomes the last event;
        /// without it the error is thrown to the reader. The instance owns <paramref name="operation"/>.
        /// </summary>
        internal A2AEventStream(IAsyncEnumerable<StreamResponse> source, Func<StreamResponse, object> wrap, Func<Exception, object>? onError, Action<Exception> log, VoltaicOperation? operation, CancellationToken token)
        {
            _Stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            _Wrap = wrap;
            _OnError = onError;
            _Log = log;
            _Operation = operation;
            _Events = source.GetAsyncEnumerator(_Stop.Token);
            _Next = _Events.MoveNextAsync().AsTask();
        }

        /// <summary>
        /// Creates a stream that only reports an error.
        /// </summary>
        internal A2AEventStream(Exception refused, Func<Exception, object> onError, Action<Exception> log, VoltaicOperation? operation)
        {
            _Stop = new CancellationTokenSource();
            _Wrap = item => item;
            _OnError = onError;
            _Log = log;
            _Operation = operation;
            _Refused = refused;
        }

        /// <summary>
        /// Waits for the first event or the end of the stream, at most <paramref name="limit"/>, and throws when the stream
        /// failed before it.
        /// </summary>
        internal async Task WaitForFirstAsync(TimeSpan limit, CancellationToken token)
        {
            using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            await Task.WhenAny(_Next, Task.Delay(limit, wait.Token)).ConfigureAwait(false);
            wait.Cancel();
            if (_Next.IsFaulted || _Next.IsCanceled) await _Next.ConfigureAwait(false);
        }

        internal async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync([EnumeratorCancellation] CancellationToken token = default)
        {
            yield return _Prelude;
            while (true)
            {
                Exception? failure = _Refused;
                bool more = false;
                if (failure == null)
                {
                    try
                    {
                        more = await _Next.WaitAsync(token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                }

                if (failure != null)
                {
                    _Operation?.Fail(failure);
                    _Log(failure);
                    if (_OnError == null || token.IsCancellationRequested) throw Rethrow(failure);
                    yield return Encode(_OnError(failure));
                    yield break;
                }

                if (!more) yield break;
                yield return Encode(_Wrap(_Events!.Current));
                _Next = _Events.MoveNextAsync().AsTask();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _IsDisposed, 1) != 0) return;

            // Disposing an enumerator that is still waiting for an event is an error, so the wait is canceled first.
            _Stop.Cancel();
            await Task.WhenAny(_Next).ConfigureAwait(false);
            _ = _Next.Exception;
            if (_Events != null) await _Events.DisposeAsync().ConfigureAwait(false);
            _Operation?.Dispose();
            _Stop.Dispose();
        }

        private static Exception Rethrow(Exception ex)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex);
            return ex;
        }

        private static byte[] Encode(object value)
        {
            return Encoding.UTF8.GetBytes("data: " + VoltaicJsonSerializer.Serialize(value, A2AJson.DefaultOptions) + "\n\n");
        }
    }
}
