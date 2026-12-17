namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Text.Json;
    using Voltaic.Core;

    /// <summary>
    /// Produces the bytes an Agent Card signature covers (A2A v1.0 section 8.4.1): the card without <c>signatures</c>, with the
    /// field presence rules of section 5.7 applied, in the canonical JSON form of RFC 8785. Thread-safe (stateless).
    /// </summary>
    /// <remarks>
    /// Required fields are always there, with their default when the card leaves them out. <c>optional</c> fields are there when
    /// the card sets them, even to a default. Other fields are left out when they have their default value. Fields the A2A
    /// specification does not define, and the free-form <c>params</c> of an extension, are kept as they are, because the signer
    /// may have covered them.
    /// </remarks>
    public static class A2ACardCanonicalizer
    {
        /// <summary>
        /// Canonicalizes a card as Voltaic serializes it.
        /// </summary>
        /// <param name="card">The card. Must not be null. A card that was received and parsed has lost the fields Voltaic does not know; use <see cref="Canonicalize(String)"/> with the received JSON to verify one.</param>
        /// <returns>The canonical form as UTF-8 bytes.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="card"/> is null.</exception>
        /// <exception cref="JsonException">Thrown when the card has no canonical form (see <see cref="JsonCanonicalizer"/>).</exception>
        public static byte[] Canonicalize(AgentCard card)
        {
            if (card == null) throw new ArgumentNullException(nameof(card));
            return Canonicalize(VoltaicJsonSerializer.Serialize(card, A2AJson.DefaultOptions));
        }

        /// <summary>
        /// Canonicalizes a card's JSON.
        /// </summary>
        /// <param name="cardJson">The JSON of the card as it was received. Must not be null.</param>
        /// <returns>The canonical form as UTF-8 bytes.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="cardJson"/> is null.</exception>
        /// <exception cref="JsonException">Thrown when the text is not a JSON object or has no canonical form (see <see cref="JsonCanonicalizer"/>).</exception>
        public static byte[] Canonicalize(string cardJson)
        {
            if (cardJson == null) throw new ArgumentNullException(nameof(cardJson));
            using JsonDocument document = JsonDocument.Parse(cardJson, JsonLimits.Document);
            return Canonicalize(document.RootElement);
        }

        internal static byte[] Canonicalize(JsonElement card)
        {
            if (card.ValueKind != JsonValueKind.Object) throw new JsonException("An Agent Card must be a JSON object.");
            StringBuilder output = new StringBuilder();
            WriteMessage(output, card, "AgentCard", 1);
            return Encoding.UTF8.GetBytes(output.ToString());
        }

        private static void WriteMessage(StringBuilder output, JsonElement value, string message, int depth)
        {
            Dictionary<string, A2ACardField> fields = A2ACardField.Of(message);
            SortedDictionary<string, string> members = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, JsonElement> member in JsonCanonicalizer.Members(value))
            {
                if (message == "AgentCard" && member.Key == "signatures") continue;
                StringBuilder text = new StringBuilder();
                if (!fields.TryGetValue(member.Key, out A2ACardField? field))
                {
                    JsonCanonicalizer.Write(text, member.Value, depth + 1);
                    members[member.Key] = text.ToString();
                    continue;
                }

                // In the JSON form of Protocol Buffers, null means that the field is not set.
                if (member.Value.ValueKind == JsonValueKind.Null) continue;
                WriteField(text, member.Value, field, depth + 1);
                string json = text.ToString();
                if (field.KeepsDefault || json != field.DefaultJson) members[member.Key] = json;
            }

            foreach (KeyValuePair<string, A2ACardField> field in fields)
            {
                if (!field.Value.IsRequired || members.ContainsKey(field.Key)) continue;
                StringBuilder text = new StringBuilder();
                using JsonDocument empty = JsonDocument.Parse(field.Value.DefaultJson);
                WriteField(text, empty.RootElement, field.Value, depth + 1);
                members[field.Key] = text.ToString();
            }

            output.Append('{');
            bool first = true;
            foreach (KeyValuePair<string, string> member in members)
            {
                if (!first) output.Append(',');
                first = false;
                JsonCanonicalizer.WriteString(output, member.Key);
                output.Append(':').Append(member.Value);
            }

            output.Append('}');
        }

        private static void WriteField(StringBuilder output, JsonElement value, A2ACardField field, int depth)
        {
            // A value of the wrong shape is kept as it is, so the signature decides.
            if (field.Message == null || (!field.IsCollection && value.ValueKind != JsonValueKind.Object))
            {
                JsonCanonicalizer.Write(output, value, depth);
                return;
            }

            if (!field.IsCollection)
            {
                WriteMessage(output, value, field.Message, depth);
                return;
            }

            bool first = true;
            if (value.ValueKind == JsonValueKind.Array)
            {
                output.Append('[');
                foreach (JsonElement item in value.EnumerateArray())
                {
                    if (!first) output.Append(',');
                    first = false;
                    WriteItem(output, item, field.Message, depth + 1);
                }

                output.Append(']');
            }
            else if (value.ValueKind == JsonValueKind.Object)
            {
                output.Append('{');
                foreach (KeyValuePair<string, JsonElement> item in JsonCanonicalizer.Members(value))
                {
                    if (!first) output.Append(',');
                    first = false;
                    JsonCanonicalizer.WriteString(output, item.Key);
                    output.Append(':');
                    WriteItem(output, item.Value, field.Message, depth + 1);
                }

                output.Append('}');
            }
            else
            {
                JsonCanonicalizer.Write(output, value, depth);
            }
        }

        private static void WriteItem(StringBuilder output, JsonElement item, string message, int depth)
        {
            if (item.ValueKind == JsonValueKind.Object) WriteMessage(output, item, message, depth);
            else JsonCanonicalizer.Write(output, item, depth);
        }
    }
}
