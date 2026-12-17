namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Http;
    using Microsoft.AspNetCore.Server.Kestrel.Core;
    using Microsoft.Extensions.Hosting;
    using Microsoft.Extensions.Logging;
    using Voltaic.A2A;
    using Voltaic.Core;

    /// <summary>
    /// One <see cref="A2AEndpoint"/> on one kind of host: <c>listener</c> (<see cref="A2AHttpServer"/>), <c>grpc</c>
    /// (<see cref="A2AGrpcServer"/>), <c>bare</c> (no socket), or <c>aspnet</c> (ASP.NET Core). A bearer token is the caller's
    /// name.
    /// </summary>
    internal sealed class A2AHostFixture : IAsyncDisposable
    {
        private readonly List<IDisposable> _Owned = new List<IDisposable>();
        private WebApplication? _App;

        private A2AHostFixture(string target, A2AEndpoint endpoint)
        {
            string[] parts = target.Split('/');
            Host = parts[0];
            Binding = parts[0] == "grpc" ? "grpc" : parts[1];
            Endpoint = endpoint;
        }

        /// <summary>
        /// Every host with every binding it serves.
        /// </summary>
        public static IReadOnlyList<string> Targets { get; } = new[] { "listener/jsonrpc", "listener/rest", "grpc", "bare/jsonrpc", "bare/rest", "aspnet/jsonrpc", "aspnet/rest" };

        public string Host { get; }

        public string Binding { get; }

        public A2AEndpoint Endpoint { get; }

        public string BaseUrl { get; private set; } = "http://endpoint.test";

        public static AuthenticationResult? Authenticate(string? user)
        {
            return String.IsNullOrEmpty(user) ? null : new AuthenticationResult { IsAuthenticated = true, Principal = user };
        }

        public static A2AEndpoint EndpointOf(IA2AAgentHandler handler, IA2ATaskStore? store = null, Action<AgentCard>? card = null)
        {
            AgentCard agentCard = A2ABindingFixture.CreateCard("https://agent.example.com");
            card?.Invoke(agentCard);
            return new A2AEndpoint(new A2AAgent(String.Empty, agentCard, handler, store));
        }

        public static async Task<A2AHostFixture> StartAsync(string target, A2AEndpoint endpoint, CancellationToken token)
        {
            AppContext.SetSwitch("System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);
            A2AHostFixture fixture = new A2AHostFixture(target, endpoint);
            fixture._Owned.Add(endpoint);
            if (fixture.Host == "bare") return fixture;

            int port = TestPorts.GetFreePort();
            fixture.BaseUrl = $"http://localhost:{port}";
            if (fixture.Host == "listener")
            {
                A2AHttpServer server = new A2AHttpServer(endpoint, "localhost", port);
                server.AuthenticationHandler = request => Task.FromResult(Authenticate(UserOf(request.Headers["Authorization"])) ?? new AuthenticationResult { IsAuthenticated = true });
                fixture._Owned.Insert(0, server);
                await server.StartAsync(token).ConfigureAwait(false);
            }
            else if (fixture.Host == "grpc")
            {
                A2AGrpcServer server = new A2AGrpcServer(endpoint, "localhost", port);
                server.AuthenticationHandler = context => Task.FromResult(Authenticate(UserOf(context.Request.RetrieveHeaderValue("Authorization"))) ?? new AuthenticationResult { IsAuthenticated = true });
                fixture._Owned.Insert(0, server);
                await server.StartAsync(token).ConfigureAwait(false);
            }
            else
            {
                WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
                builder.Logging.ClearProviders();
                builder.WebHost.ConfigureKestrel(options => options.ListenLocalhost(port, listen => listen.Protocols = HttpProtocols.Http1));
                fixture._App = builder.Build();
                fixture._App.Run(context => HandleAsync(endpoint, context));
                await fixture._App.StartAsync(token).ConfigureAwait(false);
            }

            return fixture;
        }

        /// <summary>
        /// Creates a client for one user (null for an anonymous one) and tenant.
        /// </summary>
        public A2ATestCaller CallerAs(string? user, string? tenant = null, string path = "")
        {
            HttpMessageHandler transport = Host == "bare" ? new EndpointHttpHandler(Endpoint) : new SocketsHttpHandler { EnableMultipleHttp2Connections = true };
            HttpClient client = new HttpClient(transport) { Timeout = TimeSpan.FromSeconds(30) };
            if (user != null) client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + user);
            A2ATestCaller caller = new A2ATestCaller(Binding, BaseUrl + path, client, tenant);
            _Owned.Insert(0, caller);
            return caller;
        }

        public async ValueTask DisposeAsync()
        {
            if (_App != null)
            {
                using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _App.StopAsync(limit.Token).ConfigureAwait(false);
                await _App.DisposeAsync().ConfigureAwait(false);
            }

            foreach (IDisposable owned in _Owned) owned.Dispose();
        }

        private static string? UserOf(string? authorization)
        {
            return authorization != null && authorization.StartsWith("Bearer ", StringComparison.Ordinal) ? authorization.Substring(7) : null;
        }

        // The adapter the README shows.
        private static async Task HandleAsync(A2AEndpoint endpoint, HttpContext context)
        {
            A2AEndpointRequest request = new A2AEndpointRequest
            {
                Method = context.Request.Method,
                Path = context.Request.Path.ToUriComponent(),
                Query = context.Request.QueryString.Value ?? String.Empty,
                Body = context.Request.Body,
                Caller = Authenticate(UserOf(context.Request.Headers.Authorization))
            };
            foreach (KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues> header in context.Request.Headers) request.Headers[header.Key] = header.Value.ToString();

            await using A2AEndpointResponse response = await endpoint.HandleAsync(request, context.RequestAborted).ConfigureAwait(false);
            context.Response.StatusCode = response.StatusCode;
            foreach (KeyValuePair<string, string> header in response.Headers) context.Response.Headers[header.Key] = header.Value;
            await response.WriteToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
        }
    }
}
