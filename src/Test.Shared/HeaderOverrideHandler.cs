namespace Test.Shared
{
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Replaces one request header before it is sent (null removes it), so a test can send what a client never would.
    /// </summary>
    internal sealed class HeaderOverrideHandler : DelegatingHandler
    {
        private readonly string _Name;

        public HeaderOverrideHandler(string name, string? value)
            : base(new SocketsHttpHandler { EnableMultipleHttp2Connections = true })
        {
            _Name = name;
            Value = value;
        }

        public string? Value { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Remove(_Name);
            if (Value != null) request.Headers.TryAddWithoutValidation(_Name, Value);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
