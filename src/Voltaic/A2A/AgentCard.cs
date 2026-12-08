namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// An A2A Agent Card: the self-describing document an agent publishes (at <c>/.well-known/agent-card.json</c>)
    /// to advertise its identity, endpoints, capabilities, skills, and security requirements.
    /// Instances are plain data objects and are not thread-safe.
    /// </summary>
    public class AgentCard
    {
        /// <summary>
        /// Gets or sets the human-readable agent name. Default is an empty string.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a human-readable description of what the agent does. Default is an empty string.
        /// </summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the agent's own version string (not the A2A protocol version). Default is an empty string.
        /// </summary>
        public string Version { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets an optional URL of documentation for the agent. Null when not provided.
        /// </summary>
        public string? DocumentationUrl { get; set; }

        /// <summary>
        /// Gets or sets an optional URL of an icon for the agent. Null when not provided.
        /// </summary>
        public string? IconUrl { get; set; }

        /// <summary>
        /// Gets or sets the endpoints the agent serves, each with its URL, protocol binding, and protocol version.
        /// The first entry is the preferred interface. Default is an empty list.
        /// </summary>
        public List<AgentInterface> SupportedInterfaces { get; set; } = new List<AgentInterface>();

        /// <summary>
        /// Gets or sets the optional protocol features the agent supports. Default is an instance with every capability unset.
        /// </summary>
        public AgentCapabilities Capabilities { get; set; } = new AgentCapabilities();

        /// <summary>
        /// Gets or sets the organization that provides the agent. Null when not provided.
        /// </summary>
        public AgentProvider? Provider { get; set; }

        /// <summary>
        /// Gets or sets the skills (distinct capabilities) the agent offers. Default is an empty list.
        /// </summary>
        public List<AgentSkill> Skills { get; set; } = new List<AgentSkill>();

        /// <summary>
        /// Gets or sets the media types the agent accepts as input across all skills, for example <c>text/plain</c>.
        /// Default is an empty list.
        /// </summary>
        public List<string> DefaultInputModes { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets the media types the agent produces as output across all skills. Default is an empty list.
        /// </summary>
        public List<string> DefaultOutputModes { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets the security schemes available to authenticate to the agent, keyed by scheme name.
        /// Null when the agent declares none.
        /// </summary>
        public Dictionary<string, SecurityScheme>? SecuritySchemes { get; set; }

        /// <summary>
        /// Gets or sets the security requirements that apply to all agent interactions; each entry is one acceptable
        /// combination of schemes. Null when none are declared.
        /// </summary>
        public List<SecurityRequirement>? SecurityRequirements { get; set; }

        /// <summary>
        /// Gets or sets JSON Web Signatures computed over the Agent Card. Null when the card is unsigned.
        /// </summary>
        public List<AgentCardSignature>? Signatures { get; set; }
    }
}
