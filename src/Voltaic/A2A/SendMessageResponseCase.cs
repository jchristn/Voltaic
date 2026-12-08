namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Identifies which payload a <see cref="SendMessageResponse"/> carries.
    /// </summary>
    public enum SendMessageResponseCase
    {
        /// <summary>
        /// No payload is set.
        /// </summary>
        None,

        /// <summary>
        /// <see cref="SendMessageResponse.Task"/> is set.
        /// </summary>
        Task,

        /// <summary>
        /// <see cref="SendMessageResponse.Message"/> is set.
        /// </summary>
        Message
    }
}
