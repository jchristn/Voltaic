namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// A distinct capability an agent offers, described for clients and routing. Instances are not thread-safe.
    /// </summary>
    public class AgentSkill
    {
        /// <summary>
        /// Gets or sets the skill identifier, unique within the agent. Default is an empty string.
        /// </summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the human-readable skill name. Default is an empty string.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a description of what the skill does. Default is an empty string.
        /// </summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets keywords describing the skill. Default is an empty list.
        /// </summary>
        public List<string> Tags { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets example prompts or scenarios the skill handles. Null when none are provided.
        /// </summary>
        public List<string>? Examples { get; set; }

        /// <summary>
        /// Gets or sets the input media types this skill accepts, overriding <see cref="AgentCard.DefaultInputModes"/>.
        /// Null to use the card defaults.
        /// </summary>
        public List<string>? InputModes { get; set; }

        /// <summary>
        /// Gets or sets the output media types this skill produces, overriding <see cref="AgentCard.DefaultOutputModes"/>.
        /// Null to use the card defaults.
        /// </summary>
        public List<string>? OutputModes { get; set; }

        /// <summary>
        /// Gets or sets security requirements specific to this skill. Null when the card-level requirements apply.
        /// </summary>
        public List<SecurityRequirement>? SecurityRequirements { get; set; }
    }
}
