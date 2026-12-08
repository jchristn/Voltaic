namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Identifies which content variant a <see cref="Part"/> carries.
    /// </summary>
    public enum PartContentCase
    {
        /// <summary>
        /// No content is set.
        /// </summary>
        None,

        /// <summary>
        /// <see cref="Part.Text"/> is set.
        /// </summary>
        Text,

        /// <summary>
        /// <see cref="Part.Raw"/> is set.
        /// </summary>
        Raw,

        /// <summary>
        /// <see cref="Part.Url"/> is set.
        /// </summary>
        Url,

        /// <summary>
        /// <see cref="Part.Data"/> is set.
        /// </summary>
        Data
    }
}
