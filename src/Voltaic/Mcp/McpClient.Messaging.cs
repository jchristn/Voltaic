namespace Voltaic.Mcp
{
    using System;
    using System.Linq;
    using System.Collections.Generic;
    using System.IO;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    public partial class McpClient
    {
        private async Task SendRequestAsync(JsonRpcRequest request, CancellationToken token = default)
        {
            await SendJsonAsync(VoltaicJsonSerializer.Serialize(request), token).ConfigureAwait(false);
        }

        private async Task SendJsonAsync(string json, CancellationToken token)
        {
            if (_StdinWriter == null)
                throw new InvalidOperationException("stdin is not initialized");

            await _SendLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await _StdinWriter.WriteLineAsync(json).ConfigureAwait(false);
                await _StdinWriter.FlushAsync().ConfigureAwait(false);
            }
            finally
            {
                _SendLock.Release();
            }

            LogMessage($"Sent: {json}");
        }

        // A JSON-RPC batch from the server: responses and notifications are processed one by one, and the requests are
        // answered together in one array.
        private void ProcessBatch(string batchJson)
        {
            JsonRpcResponse? refused = _RequestDispatcher.RefuseBatch();
            if (refused != null)
            {
                // The negotiated revision has no batches: the whole batch is answered with one Invalid Request error.
                LogMessage("Refusing a JSON-RPC batch from the server; the negotiated protocol version does not allow batches.");
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await SendJsonAsync(VoltaicJsonSerializer.Serialize(refused), _CancellationTokenSource?.Token ?? CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        LogMessage($"Could not refuse a batch: {ex.Message}");
                    }
                });
                return;
            }

            ClientBatch batch;
            try
            {
                batch = ClientBatch.Parse(batchJson, _RequestDispatcher);
            }
            catch (JsonException ex)
            {
                LogMessage($"Ignoring a malformed batch: {ex.Message}");
                return;
            }

            foreach (string raw in batch.Others) ProcessResponse(raw);
            if (batch.Requests.Count == 0 && batch.Errors.Count == 0) return;
            _ = Task.Run(async () =>
            {
                CancellationToken token = _CancellationTokenSource?.Token ?? CancellationToken.None;
                try
                {
                    // Requests the server cancelled get no response; a batch with nothing left is not answered.
                    // Invalid elements (and an empty batch) are answered with Invalid Request errors, as JSON-RPC 2.0 requires.
                    List<JsonRpcResponse> responses = new List<JsonRpcResponse>(batch.Errors);
                    responses.AddRange(await _RequestDispatcher.DispatchBatchAsync(batch.Requests, token).ConfigureAwait(false));
                    if (responses.Count > 0) await SendJsonAsync(VoltaicJsonSerializer.Serialize(responses), token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    LogMessage($"Could not answer a batch of server requests: {ex.Message}");
                }
            });
        }

        // Tells the server to stop working on a request the client gave up on (timeout or cancellation), as MCP asks;
        // initialize is never cancelled.
        private void SendCancellation(string method, int id, bool cancelledByCaller)
        {
            if (method == "initialize") return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await NotifyAsync("notifications/cancelled", new McpCancelledNotification
                    {
                        RequestId = id,
                        Reason = cancelledByCaller ? "The request was cancelled by the client." : "The request timed out."
                    }).ConfigureAwait(false);
                }
                catch
                {
                    // The connection may be closed.
                }
            });
        }

        private async Task AnswerServerRequestAsync(JsonRpcRequest request)
        {
            CancellationToken token = _CancellationTokenSource?.Token ?? CancellationToken.None;
            try
            {
                JsonRpcResponse? response = await _RequestDispatcher.DispatchAsync(request, token).ConfigureAwait(false);
                if (response == null) return;
                await SendJsonAsync(VoltaicJsonSerializer.Serialize(response), token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogMessage($"Could not answer server request {request.Method}: {ex.Message}");
            }
        }

        private async Task ReceiveLoop(CancellationToken token)
        {
            try
            {
                StreamReader? stdout = _StdoutReader;
                if (stdout == null) return;
                BoundedLineReader lines = new BoundedLineReader(stdout, () => _MaxMessageSize);
                while (!token.IsCancellationRequested)
                {
                    string? line = await lines.ReadLineAsync(token).ConfigureAwait(false);
                    if (line == null)
                    {
                        LogMessage("MCP server stdout closed");
                        break;
                    }

                    if (lines.LastLineTooLarge)
                    {
                        LogMessage($"Closing: a message from the server exceeded MaxMessageSize ({_MaxMessageSize} bytes)");
                        _ = Task.Run(() => Shutdown());
                        break;
                    }

                    ProcessResponse(line);
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    LogMessage($"Receive error: {ex.Message}");
                }
            }
            finally
            {
                // A loop stopped by Disconnect (its token cancelled) leaves the flag to Disconnect, so it never clears the
                // flag of a connection made right after.
                if (!token.IsCancellationRequested)
                {
                    // The connection dropped: calls waiting for a response fail now instead of timing out.
                    _IsConnected = false;
                    FailPendingRequests();
                }
            }
        }

        private async Task StderrLoop(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested && _StderrReader != null)
                {
                    string? line = await _StderrReader.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) break;

                    LogMessage($"[SERVER STDERR] {line}");
                }
            }
            catch
            {
                // Swallow stderr errors
            }
        }

        // Raises NotificationReceived, isolating each handler's exceptions.
        private void RaiseNotificationReceived(JsonRpcRequest notification)
        {
            EventHandler<JsonRpcRequest>? handlers = NotificationReceived;
            if (handlers == null) return;
            foreach (Delegate handler in handlers.GetInvocationList())
            {
                try
                {
                    ((EventHandler<JsonRpcRequest>)handler)(this, notification);
                }
                catch (Exception ex)
                {
                    LogMessage($"Error in NotificationReceived handler: {ex.Message}");
                }
            }
        }

        // Fails every call still waiting for a response, because the connection they were sent on is gone.
        private void FailPendingRequests()
        {
            VoltaicInstruments.ConnectionLost(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportStdio);
            foreach (ClientPendingRequest pending in _PendingRequests.Values)
            {
                pending.TaskCompletionSource.TrySetException(new IOException("The connection closed before the response arrived."));
            }
        }

        private void ProcessResponse(string responseString)
        {
            try
            {
                LogMessage($"Received: {responseString}");

                if (responseString.TrimStart().StartsWith("[", StringComparison.Ordinal))
                {
                    ProcessBatch(responseString);
                    return;
                }

                // A request from the server (method and id) must be answered, never mistaken for a response.
                JsonRpcRequest? serverRequest = ClientRequestDispatcher.ParseRequest(responseString);
                if (serverRequest != null)
                {
                    _RequestDispatcher.Reserve(serverRequest.Id);
                    _ = Task.Run(() => AnswerServerRequestAsync(serverRequest));
                    return;
                }

                JsonRpcResponse? response = VoltaicJsonSerializer.Deserialize<JsonRpcResponse>(responseString, JsonLimits.Serializer);
                if (response != null && response.Id != null)
                {
                    object lookupKey = response.Id;
                    if (Int32.TryParse(VoltaicJsonSerializer.Serialize(response.Id), out int numericId))
                    {
                        lookupKey = numericId;
                    }

                    if (_PendingRequests.TryRemove(lookupKey, out ClientPendingRequest? pendingRequest))
                    {
                        // The latest progress update the rate limit held back arrives before the response.
                        JsonRpcRequest? heldProgress = _ProgressTracker.TakePending(pendingRequest.Request.Params);
                        if (heldProgress != null) RaiseNotificationReceived(heldProgress);

                        RaiseResponseReceived(pendingRequest, response);
                        pendingRequest.TaskCompletionSource.SetResult(response);
                    }
                }
                else
                {
                    JsonRpcRequest? notification = VoltaicJsonSerializer.Deserialize<JsonRpcRequest>(responseString, JsonLimits.Serializer);
                    if (notification != null && notification.Id == null)
                    {
                        // A cancellation of a request the server sent stops its handler; the notification is still raised.
                        _RequestDispatcher.TryHandleCancellation(notification);

                        // Progress reaches the application only for a request in flight, at a bounded rate.
                        if (!_ProgressTracker.Accept(notification))
                        {
                            LogMessage("Dropped a progress notification for an unknown progress token, or above the progress rate limit");
                            return;
                        }

                        // Invoke each handler individually to ensure exception isolation
                        if (NotificationReceived != null)
                        {
                            foreach (Delegate handler in NotificationReceived.GetInvocationList())
                            {
                                try
                                {
                                    ((EventHandler<JsonRpcRequest>)handler)(this, notification);
                                }
                                catch (Exception ex)
                                {
                                    LogMessage($"Error in NotificationReceived handler: {ex.Message}");
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogMessage($"Error processing response: {ex.Message}");
            }
        }
    }
}
