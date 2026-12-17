namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// A JSON Web Key Set (RFC 7517) of public keys. Serve <see cref="ToJson"/> at the URL your card signatures name in
    /// <c>jku</c>, so that others can verify them. Not thread-safe while it is being changed.
    /// </summary>
    public sealed class A2AJsonWebKeySet
    {
        /// <summary>
        /// Gets or sets the keys. Default is an empty list.
        /// </summary>
        [JsonPropertyName("keys")]
        public List<A2AJsonWebKey> Keys { get; set; } = new List<A2AJsonWebKey>();

        /// <summary>
        /// Reads a key set. Keys of other types and members this class does not know are dropped, private ones included.
        /// </summary>
        /// <param name="json">The JSON. Must not be null.</param>
        /// <returns>The key set.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="json"/> is null.</exception>
        /// <exception cref="JsonException">Thrown when the text is not a key set.</exception>
        public static A2AJsonWebKeySet Parse(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            using JsonDocument document = JsonDocument.Parse(json, JsonLimits.Document);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("keys", out JsonElement keys) || keys.ValueKind != JsonValueKind.Array)
            {
                throw new JsonException("A JSON Web Key Set must be an object with a keys array.");
            }

            A2AJsonWebKeySet set = new A2AJsonWebKeySet();
            foreach (JsonElement key in keys.EnumerateArray())
            {
                // One key of a kind this library does not know must not make the others unusable.
                if (key.ValueKind != JsonValueKind.Object || !key.TryGetProperty("kty", out JsonElement type) || type.ValueKind != JsonValueKind.String) continue;
                if (!type.ValueEquals("EC") && !type.ValueEquals("RSA")) continue;
                set.Keys.Add(VoltaicJsonSerializer.Deserialize<A2AJsonWebKey>(key.GetRawText(), A2AJson.DefaultOptions)!);
            }

            return set;
        }

        /// <summary>
        /// Writes the key set as JSON.
        /// </summary>
        /// <returns>The JSON, which contains public members only.</returns>
        public string ToJson()
        {
            return VoltaicJsonSerializer.Serialize(this, A2AJson.DefaultOptions);
        }
    }
}
