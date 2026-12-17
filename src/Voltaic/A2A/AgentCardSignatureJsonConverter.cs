namespace Voltaic.A2A
{
    using System;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Writes <see cref="AgentCardSignature.Header"/> as the JSON object the A2A specification defines, and reads that
    /// shape and the string Voltaic 2.5.0 and earlier wrote.
    /// </summary>
    internal sealed class AgentCardSignatureJsonConverter : JsonConverter<AgentCardSignature>
    {
        public override AgentCardSignature? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;

            using (JsonDocument document = JsonDocument.ParseValue(ref reader))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("An Agent Card signature must be a JSON object.");

                AgentCardSignature signature = new AgentCardSignature();
                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                {
                    if (StringComparer.OrdinalIgnoreCase.Equals(property.Name, "protected")) signature.Protected = Text(property);
                    else if (StringComparer.OrdinalIgnoreCase.Equals(property.Name, "signature")) signature.Signature = Text(property);
                    else if (StringComparer.OrdinalIgnoreCase.Equals(property.Name, "header"))
                    {
                        signature.Header = property.Value.ValueKind == JsonValueKind.Object ? property.Value.GetRawText() : Text(property);
                    }
                }

                return signature;
            }
        }

        public override void Write(Utf8JsonWriter writer, AgentCardSignature value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString(Name("Protected", options), value.Protected ?? String.Empty);
            writer.WriteString(Name("Signature", options), value.Signature ?? String.Empty);
            if (!String.IsNullOrWhiteSpace(value.Header))
            {
                // A header that is not a JSON object cannot be a JWS header, so it is left out, as on gRPC.
                JsonDocument? header = null;
                try
                {
                    header = JsonDocument.Parse(value.Header, JsonLimits.Document);
                }
                catch (JsonException)
                {
                }

                using (header)
                {
                    if (header != null && header.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        writer.WritePropertyName(Name("Header", options));
                        header.RootElement.WriteTo(writer);
                    }
                }
            }

            writer.WriteEndObject();
        }

        private static string Name(string member, JsonSerializerOptions options)
        {
            return options.PropertyNamingPolicy?.ConvertName(member) ?? member;
        }

        private static string Text(JsonProperty property)
        {
            if (property.Value.ValueKind == JsonValueKind.Null) return String.Empty;
            if (property.Value.ValueKind != JsonValueKind.String) throw new JsonException($"The Agent Card signature member '{property.Name}' has the wrong type.");
            return property.Value.GetString() ?? String.Empty;
        }
    }
}
