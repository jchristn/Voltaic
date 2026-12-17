namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Voltaic.Core;

    /// <summary>
    /// Writes the scopes of a scheme as the <c>{"list": [...]}</c> object the A2A specification defines, and reads that shape
    /// and the bare array Voltaic 2.6.0 and earlier wrote.
    /// </summary>
    internal sealed class SecurityRequirementJsonConverter : JsonConverter<SecurityRequirement>
    {
        public override SecurityRequirement? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            using JsonDocument document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("A security requirement must be a JSON object.");

            SecurityRequirement requirement = new SecurityRequirement();
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(property.Name, "schemes") || property.Value.ValueKind == JsonValueKind.Null) continue;
                if (property.Value.ValueKind != JsonValueKind.Object) throw new JsonException("The schemes of a security requirement must be a JSON object.");
                requirement.Schemes = new Dictionary<string, List<string>>();
                foreach (JsonProperty scheme in property.Value.EnumerateObject()) requirement.Schemes[scheme.Name] = Scopes(scheme.Value);
            }

            return requirement;
        }

        public override void Write(Utf8JsonWriter writer, SecurityRequirement value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            if (value.Schemes != null)
            {
                writer.WriteStartObject(options.PropertyNamingPolicy?.ConvertName("Schemes") ?? "Schemes");
                foreach (KeyValuePair<string, List<string>> scheme in value.Schemes)
                {
                    writer.WriteStartObject(scheme.Key);
                    writer.WriteStartArray("list");
                    foreach (string scope in scheme.Value ?? new List<string>()) writer.WriteStringValue(scope);
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        private static List<string> Scopes(JsonElement value)
        {
            List<string> scopes = new List<string>();
            if (value.ValueKind == JsonValueKind.Object)
            {
                if (!value.TryGetProperty("list", out value)) return scopes;
            }

            if (value.ValueKind == JsonValueKind.Null) return scopes;
            if (value.ValueKind != JsonValueKind.Array) throw new JsonException("The scopes of a security scheme must be a list.");
            foreach (JsonElement scope in value.EnumerateArray())
            {
                if (scope.ValueKind != JsonValueKind.String) throw new JsonException("A scope must be a string.");
                scopes.Add(scope.GetString()!);
            }

            return scopes;
        }
    }
}
