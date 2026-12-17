namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Pipelines;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.A2A;
    using Voltaic.Core;

    /// <summary>
    /// Passes the requests of an <see cref="HttpClient"/> straight to an <see cref="A2AEndpoint"/>, with no socket: the
    /// smallest possible host.
    /// </summary>
    internal sealed class EndpointHttpHandler : HttpMessageHandler
    {
        private readonly A2AEndpoint _Endpoint;

        public EndpointHttpHandler(A2AEndpoint endpoint)
        {
            _Endpoint = endpoint;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            A2AEndpointRequest call = new A2AEndpointRequest
            {
                Method = request.Method.Method,
                Path = request.RequestUri!.AbsolutePath,
                Query = request.RequestUri.Query,
                Caller = A2AHostFixture.Authenticate(request.Headers.Authorization?.Parameter),
                Body = request.Content == null ? Stream.Null : await request.Content.ReadAsStreamAsync(token).ConfigureAwait(false)
            };
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers) call.Headers[header.Key] = String.Join(", ", header.Value);

            CancellationTokenSource closed = new CancellationTokenSource();
            A2AEndpointResponse response = await _Endpoint.HandleAsync(call, token).ConfigureAwait(false);
            HttpResponseMessage message = new HttpResponseMessage((HttpStatusCode)response.StatusCode) { RequestMessage = request };
            if (response.Events == null)
            {
                message.Content = new ByteArrayContent(response.Body.ToArray());
                await response.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                Pipe pipe = new Pipe();
                message.Content = new StreamContent(new ClosingStream(pipe.Reader.AsStream(), closed));
                _ = Task.Run(async () =>
                {
                    Exception? failure = null;
                    try
                    {
                        await response.WriteToAsync(pipe.Writer.AsStream(), closed.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }

                    await response.DisposeAsync().ConfigureAwait(false);
                    await pipe.Writer.CompleteAsync(failure).ConfigureAwait(false);
                });
            }

            foreach (KeyValuePair<string, string> header in response.Headers)
            {
                if (!message.Headers.TryAddWithoutValidation(header.Key, header.Value)) message.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            return message;
        }
    }
}
