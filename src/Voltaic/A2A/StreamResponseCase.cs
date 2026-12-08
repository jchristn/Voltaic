namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Identifies which payload a <see cref="StreamResponse"/> carries.
    /// </summary>
    public enum StreamResponseCase
    {
        /// <summary>
        /// No payload is set.
        /// </summary>
        None,

        /// <summary>
        /// <see cref="StreamResponse.Task"/> is set.
        /// </summary>
        Task,

        /// <summary>
        /// <see cref="StreamResponse.Message"/> is set.
        /// </summary>
        Message,

        /// <summary>
        /// <see cref="StreamResponse.StatusUpdate"/> is set.
        /// </summary>
        StatusUpdate,

        /// <summary>
        /// <see cref="StreamResponse.ArtifactUpdate"/> is set.
        /// </summary>
        ArtifactUpdate
    }
}
