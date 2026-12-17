namespace Voltaic.Core
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;

    /// <summary>
    /// Writes JSON in the canonical form of RFC 8785 (JSON Canonicalization Scheme), so that equal documents have equal bytes
    /// and can be hashed or signed: object members sorted by their UTF-16 names, numbers formatted as ECMAScript does, minimal
    /// string escapes, and no white space. Thread-safe (stateless).
    /// </summary>
    /// <remarks>
    /// Numbers are IEEE 754 doubles in this scheme, so integers beyond 2^53 lose precision. Send those as strings.
    /// </remarks>
    public static class JsonCanonicalizer
    {
        private const string _Hex = "0123456789abcdef";

        /// <summary>
        /// Gets the deepest nesting that is accepted: 256 levels.
        /// </summary>
        public static int MaxDepth => JsonLimits.MaxDepth;

        /// <summary>
        /// Returns the canonical form of a JSON document.
        /// </summary>
        /// <param name="json">The JSON text. Must not be null.</param>
        /// <returns>The canonical form as UTF-8 bytes.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="json"/> is null.</exception>
        /// <exception cref="JsonException">Thrown when the text is not valid JSON, is nested deeper than <see cref="MaxDepth"/>, repeats a member name in one object, or contains an unpaired surrogate or a number outside the range of a double.</exception>
        public static byte[] Canonicalize(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            byte[] bytes;
            try
            {
                bytes = new UTF8Encoding(false, true).GetBytes(json);
            }
            catch (EncoderFallbackException ex)
            {
                throw new JsonException("The JSON text contains an unpaired surrogate.", ex);
            }

            return Canonicalize(bytes);
        }

        /// <summary>
        /// Returns the canonical form of a JSON document.
        /// </summary>
        /// <param name="utf8Json">The JSON text as UTF-8 bytes, without a byte order mark.</param>
        /// <returns>The canonical form as UTF-8 bytes.</returns>
        /// <exception cref="JsonException">Thrown for the same reasons as by <see cref="Canonicalize(String)"/>, and when the bytes are not valid UTF-8.</exception>
        public static byte[] Canonicalize(ReadOnlyMemory<byte> utf8Json)
        {
            using JsonDocument document = JsonDocument.Parse(utf8Json, JsonLimits.Document);
            return Canonicalize(document.RootElement);
        }

        /// <summary>
        /// Returns the canonical form of a JSON value.
        /// </summary>
        /// <param name="value">The value. Must not be undefined.</param>
        /// <returns>The canonical form as UTF-8 bytes.</returns>
        /// <exception cref="JsonException">Thrown for the same reasons as by <see cref="Canonicalize(String)"/>.</exception>
        public static byte[] Canonicalize(JsonElement value)
        {
            StringBuilder output = new StringBuilder();
            Write(output, value, 1);
            return Encoding.UTF8.GetBytes(output.ToString());
        }

        internal static void Write(StringBuilder output, JsonElement value, int depth)
        {
            if (depth > MaxDepth + 1) throw new JsonException($"The JSON is nested deeper than {MaxDepth} levels.");
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    SortedDictionary<string, JsonElement> members = Members(value);
                    output.Append('{');
                    bool first = true;
                    foreach (KeyValuePair<string, JsonElement> member in members)
                    {
                        if (!first) output.Append(',');
                        first = false;
                        WriteString(output, member.Key);
                        output.Append(':');
                        Write(output, member.Value, depth + 1);
                    }

                    output.Append('}');
                    break;
                case JsonValueKind.Array:
                    output.Append('[');
                    int index = 0;
                    foreach (JsonElement item in value.EnumerateArray())
                    {
                        if (index++ > 0) output.Append(',');
                        Write(output, item, depth + 1);
                    }

                    output.Append(']');
                    break;
                case JsonValueKind.String:
                    WriteString(output, Text(value));
                    break;
                case JsonValueKind.Number:
                    output.Append(FormatNumber(value.GetDouble()));
                    break;
                case JsonValueKind.True:
                    output.Append("true");
                    break;
                case JsonValueKind.False:
                    output.Append("false");
                    break;
                case JsonValueKind.Null:
                    output.Append("null");
                    break;
                default:
                    throw new JsonException("The JSON value is undefined.");
            }
        }

        // The members of an object in canonical order. A repeated name would let two readers see different values.
        internal static SortedDictionary<string, JsonElement> Members(JsonElement value)
        {
            SortedDictionary<string, JsonElement> members = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in value.EnumerateObject())
            {
                string name;
                try
                {
                    name = property.Name;
                }
                catch (InvalidOperationException ex)
                {
                    throw new JsonException("A member name is not valid Unicode text.", ex);
                }

                if (!members.TryAdd(name, property.Value)) throw new JsonException("An object repeats a member name.");
            }

            return members;
        }

        internal static void WriteString(StringBuilder output, string text)
        {
            output.Append('"');
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '"': output.Append("\\\""); break;
                    case '\\': output.Append("\\\\"); break;
                    case '\b': output.Append("\\b"); break;
                    case '\t': output.Append("\\t"); break;
                    case '\n': output.Append("\\n"); break;
                    case '\f': output.Append("\\f"); break;
                    case '\r': output.Append("\\r"); break;
                    default:
                        if (c < ' ') output.Append("\\u00").Append(_Hex[c >> 4]).Append(_Hex[c & 15]);
                        else
                        {
                            if (Char.IsSurrogate(c))
                            {
                                if (!Char.IsHighSurrogate(c) || i + 1 >= text.Length || !Char.IsLowSurrogate(text[i + 1])) throw new JsonException("A string contains an unpaired surrogate.");
                                output.Append(c);
                                c = text[++i];
                            }

                            output.Append(c);
                        }

                        break;
                }
            }

            output.Append('"');
        }

        // ECMAScript Number::toString (ECMA-262 section 6.1.6.1.20).
        internal static string FormatNumber(double value)
        {
            if (!Double.IsFinite(value)) throw new JsonException("A number is outside the range of an IEEE 754 double.");
            if (value == 0) return "0";

            // The shortest digits that round-trip, which ECMAScript uses too: "d.dddE+xx".
            string shortest = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
            int exponent = 0;
            int e = shortest.IndexOf('E');
            if (e >= 0)
            {
                exponent = Int32.Parse(shortest.Substring(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                shortest = shortest.Substring(0, e);
            }

            int dot = shortest.IndexOf('.');
            int whole = dot < 0 ? shortest.Length : dot;
            string all = shortest.Replace(".", String.Empty);
            string digits = all.TrimStart('0');

            // The value is 0.digits times ten to the power of n.
            int n = whole + exponent - (all.Length - digits.Length);
            digits = digits.TrimEnd('0');
            int k = digits.Length;

            string result;
            if (k <= n && n <= 21) result = digits + new string('0', n - k);
            else if (n > 0 && n <= 21) result = digits.Substring(0, n) + "." + digits.Substring(n);
            else if (n > -6 && n <= 0) result = "0." + new string('0', -n) + digits;
            else
            {
                int power = n - 1;
                string mantissa = k == 1 ? digits : digits.Substring(0, 1) + "." + digits.Substring(1);
                result = mantissa + "e" + (power < 0 ? "-" : "+") + Math.Abs(power).ToString(CultureInfo.InvariantCulture);
            }

            return value < 0 ? "-" + result : result;
        }

        private static string Text(JsonElement value)
        {
            try
            {
                return value.GetString()!;
            }
            catch (InvalidOperationException ex)
            {
                throw new JsonException("A string is not valid Unicode text.", ex);
            }
        }
    }
}
