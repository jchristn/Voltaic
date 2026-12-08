namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// An output an agent produces for a task, such as a document or data set. Instances are not thread-safe.
    /// </summary>
    public class Artifact
    {
        /// <summary>
        /// Gets or sets the artifact identifier, unique within its task. Default is an empty string.
        /// </summary>
        public string ArtifactId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a human-readable artifact name. Null when not provided.
        /// </summary>
        public string? Name { get; set; }

        /// <summary>
        /// Gets or sets a description of the artifact. Null when not provided.
        /// </summary>
        public string? Description { get; set; }

        /// <summary>
        /// Gets or sets the artifact content. Default is an empty list.
        /// </summary>
        public List<Part> Parts { get; set; } = new List<Part>();

        /// <summary>
        /// Gets or sets the URIs of extensions that apply to this artifact. Null when none.
        /// </summary>
        public List<string>? Extensions { get; set; }

        /// <summary>
        /// Gets or sets optional artifact metadata. Null when none.
        /// </summary>
        public Dictionary<string, object?>? Metadata { get; set; }
    }
}
