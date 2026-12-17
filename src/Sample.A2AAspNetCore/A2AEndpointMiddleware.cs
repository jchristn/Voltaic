namespace Sample.A2AAspNetCore
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Microsoft.AspNetCore.Http;
    using Microsoft.Extensions.Primitives;
    using Voltaic.A2A;
    using Voltaic.Core;

    /// <summary>
    /// Connects ASP.NET Core to an <see cref="A2AEndpoint"/>: authenticates the request, passes it on, and writes the answer.
    /// </summary>
    internal sealed class A2AEndpointMiddleware
    {
        private readonly A2AEndpoint _Endpoint;

        public A2AEndpointMiddleware(RequestDelegate next, A2AEndpoint endpoint)
        {
            _Endpoint = endpoint;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            string path = context.Request.Path.ToUriComponent();
            AuthenticationResult? caller = Authenticate(context.Request.Headers.Authorization);
            if (caller == null && !_Endpoint.IsPublicCardRequest(context.Request.Method, path))
            {
                context.Response.StatusCode = 401;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return;
            }

            A2AEndpointRequest request = new A2AEndpointRequest
            {
                Method = context.Request.Method,
                Path = path,
                Query = context.Request.QueryString.Value ?? String.Empty,
                Body = context.Request.Body,
                Caller = caller
            };
            foreach (KeyValuePair<string, StringValues> header in context.Request.Headers) request.Headers[header.Key] = header.Value.ToString();

            await using A2AEndpointResponse response = await _Endpoint.HandleAsync(request, context.RequestAborted).ConfigureAwait(false);
            context.Response.StatusCode = response.StatusCode;
            foreach (KeyValuePair<string, string> header in response.Headers) context.Response.Headers[header.Key] = header.Value;

            // When this throws, Kestrel aborts the connection, which tells the client that the stream did not end normally.
            await response.WriteToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
        }

        // Demonstration only: the tokens "alice" and "bob" are the users. Check real credentials here.
        private static AuthenticationResult? Authenticate(string? authorization)
        {
            return authorization == "Bearer alice" || authorization == "Bearer bob"
                ? new AuthenticationResult { IsAuthenticated = true, Principal = authorization.Substring(7) }
                : null;
        }
    }
}
