namespace Sample.A2AAspNetCore
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading.Tasks;
    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Http;
    using Microsoft.Extensions.Logging;
    using Voltaic.A2A;

    /// <summary>
    /// Two A2A agents with signed cards behind one ASP.NET Core application. Each caller sees only its own tasks.
    /// </summary>
    internal static class Program
    {
        private static async Task Main(string[] args)
        {
            string baseUrl = args.Length > 0 ? args[0].TrimEnd('/') : "http://localhost:8080";
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            WebApplication app = builder.Build();
            app.Urls.Add(baseUrl);

            // Keep a real key in a key store; a key made at startup makes the cards unverifiable after a restart.
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            A2ACardSigner signer = A2ACardSigner.FromEcdsa("sample-1", key);
            string keySet = new A2AJsonWebKeySet { Keys = new List<A2AJsonWebKey> { A2AJsonWebKey.FromEcdsa("sample-1", key) } }.ToJson();

            A2AAgentRegistry agents = new A2AAgentRegistry()
                .Add(new A2AAgent("upper", await CreateCardAsync("Upper", "Writes text in capitals.", $"{baseUrl}/agents/upper", signer).ConfigureAwait(false), new TextAgent(text => text.ToUpperInvariant())))
                .Add(new A2AAgent("reverse", await CreateCardAsync("Reverse", "Reverses text.", $"{baseUrl}/agents/reverse", signer).ConfigureAwait(false), new TextAgent(text => new string(text.Reverse().ToArray()))));

            using A2AEndpoint endpoint = new A2AEndpoint(agents) { AgentsPath = "/agents", DeduplicateMessages = true };
            endpoint.Log += (_, message) => app.Logger.LogInformation("{Message}", message);

            app.MapGet("/jwks.json", () => Results.Content(keySet, "application/jwk-set+json"));
            app.UseWhen(context => context.Request.Path.StartsWithSegments("/agents"), branch => branch.UseMiddleware<A2AEndpointMiddleware>(endpoint));
            await app.RunAsync().ConfigureAwait(false);
        }

        private static async Task<AgentCard> CreateCardAsync(string name, string description, string url, A2ACardSigner signer)
        {
            AgentCard card = new AgentCard
            {
                Name = name,
                Description = description,
                Version = "1.0.0",
                SupportedInterfaces = new List<AgentInterface>
                {
                    new AgentInterface { Url = url + "/a2a", ProtocolBinding = "JSONRPC", ProtocolVersion = A2AProtocol.ProtocolVersion },
                    new AgentInterface { Url = url, ProtocolBinding = "HTTP+JSON", ProtocolVersion = A2AProtocol.ProtocolVersion }
                },
                Capabilities = new AgentCapabilities { Streaming = true },
                DefaultInputModes = new List<string> { "text/plain" },
                DefaultOutputModes = new List<string> { "text/plain" },
                Skills = new List<AgentSkill> { new AgentSkill { Id = "transform", Name = name, Description = description, Tags = new List<string> { "text" } } }
            };
            await signer.SignAsync(card).ConfigureAwait(false);
            return card;
        }
    }
}
