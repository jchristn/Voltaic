namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The sender of a <see cref="Message"/>. Serialized as <c>ROLE_USER</c>, <c>ROLE_AGENT</c>, or
    /// <c>ROLE_UNSPECIFIED</c>; the lowercase forms <c>user</c> and <c>agent</c> are also accepted when reading.
    /// </summary>
    [JsonConverter(typeof(RoleJsonConverter))]
    public enum Role
    {
        /// <summary>
        /// The role is not specified.
        /// </summary>
        Unspecified = 0,

        /// <summary>
        /// The message was sent by the client (user side).
        /// </summary>
        User = 1,

        /// <summary>
        /// The message was sent by the agent.
        /// </summary>
        Agent = 2
    }
}
