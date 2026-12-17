namespace Test.Shared
{
    using System;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Answers every request with a function, without a network.
    /// </summary>
    internal sealed class AnsweringHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _Answer;

        public AnsweringHandler(Func<HttpRequestMessage, HttpResponseMessage> answer)
        {
            _Answer = answer;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            try
            {
                return Task.FromResult(_Answer(request));
            }
            catch (HttpRequestException ex)
            {
                return Task.FromException<HttpResponseMessage>(ex);
            }
        }
    }
}
