namespace Voltaic.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using Voltaic.Core;

    internal static partial class McpSchemaValidator
    {
        #region Helpers

        private static bool IsSchema(JsonElement element)
        {
            return element.ValueKind == JsonValueKind.Object || element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False;
        }

        private static List<string> ReadTypeNames(JsonElement type)
        {
            List<string> names = new List<string>();
            if (type.ValueKind == JsonValueKind.String)
            {
                string? name = type.GetString();
                if (name != null && _KnownTypes.Contains(name, StringComparer.Ordinal)) names.Add(name);
            }
            else if (type.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement entry in type.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.String) continue;
                    string? name = entry.GetString();
                    if (name != null && _KnownTypes.Contains(name, StringComparer.Ordinal) && !names.Contains(name)) names.Add(name);
                }
            }

            return names;
        }

        private static bool TypeMatches(string type, JsonElement instance)
        {
            return type switch
            {
                "object" => instance.ValueKind == JsonValueKind.Object,
                "array" => instance.ValueKind == JsonValueKind.Array,
                "string" => instance.ValueKind == JsonValueKind.String,
                "number" => instance.ValueKind == JsonValueKind.Number,
                "integer" => instance.ValueKind == JsonValueKind.Number && IsIntegral(instance.GetRawText()),
                "boolean" => instance.ValueKind == JsonValueKind.True || instance.ValueKind == JsonValueKind.False,
                "null" => instance.ValueKind == JsonValueKind.Null,
                _ => true
            };
        }

        // Exact test on the JSON number text: the value is digits x 10^(exponent - fractionDigits), which is an
        // integer when every non-zero digit lands left of the decimal point (so 1.0 and 1e2 are integers, 1.5 is not).
        private static bool IsIntegral(string raw)
        {
            int position = 0;
            if (position < raw.Length && raw[position] == '-') position++;

            StringBuilder digits = new StringBuilder();
            while (position < raw.Length && Char.IsAsciiDigit(raw[position]))
            {
                digits.Append(raw[position]);
                position++;
            }

            int fractionDigits = 0;
            if (position < raw.Length && raw[position] == '.')
            {
                position++;
                while (position < raw.Length && Char.IsAsciiDigit(raw[position]))
                {
                    digits.Append(raw[position]);
                    fractionDigits++;
                    position++;
                }
            }

            long exponent = 0;
            if (position < raw.Length && (raw[position] == 'e' || raw[position] == 'E'))
            {
                position++;
                bool negative = false;
                if (position < raw.Length && (raw[position] == '+' || raw[position] == '-'))
                {
                    negative = raw[position] == '-';
                    position++;
                }

                while (position < raw.Length && Char.IsAsciiDigit(raw[position]))
                {
                    if (exponent < 1000000000L) exponent = (exponent * 10) + (raw[position] - '0');
                    position++;
                }

                if (negative) exponent = -exponent;
            }

            int trailingZeros = 0;
            for (int index = digits.Length - 1; index >= 0 && digits[index] == '0'; index--)
            {
                trailingZeros++;
            }

            if (trailingZeros == digits.Length)
            {
                // The value is zero.
                return true;
            }

            return exponent - fractionDigits + trailingZeros >= 0;
        }

        // JSON numbers are compared exactly, whatever their precision or range.
        private static int? CompareNumbers(JsonElement left, JsonElement right)
        {
            if (left.ValueKind != JsonValueKind.Number || right.ValueKind != JsonValueKind.Number) return null;
            McpJsonNumber? leftNumber = McpJsonNumber.Parse(left.GetRawText());
            McpJsonNumber? rightNumber = McpJsonNumber.Parse(right.GetRawText());
            if (leftNumber == null || rightNumber == null) return null;
            return McpJsonNumber.Compare(leftNumber, rightNumber);
        }

        private static bool? IsMultipleOf(JsonElement value, JsonElement divisor)
        {
            if (value.ValueKind != JsonValueKind.Number || divisor.ValueKind != JsonValueKind.Number) return null;
            McpJsonNumber? valueNumber = McpJsonNumber.Parse(value.GetRawText());
            McpJsonNumber? divisorNumber = McpJsonNumber.Parse(divisor.GetRawText());
            if (valueNumber == null || divisorNumber == null) return null;
            return McpJsonNumber.IsMultipleOf(valueNumber, divisorNumber);
        }

        // Reads a non-negative integral keyword value (such as minLength); a malformed value is ignored.
        private static bool TryGetCount(JsonElement schema, string keyword, out long count)
        {
            count = 0;
            if (!schema.TryGetProperty(keyword, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
            {
                return false;
            }

            // Read exactly: 1e400 is a (huge) count, and 2.0 is 2.
            McpJsonNumber? number = McpJsonNumber.Parse(value.GetRawText());
            if (number == null || !number.IsNonNegativeInteger) return false;
            count = number.ToCount();
            return true;
        }

        // JSON Schema measures string length in Unicode code points, so a surrogate pair counts once.
        private static long CountCodePoints(string text)
        {
            long count = 0;
            for (int index = 0; index < text.Length; index++)
            {
                if (Char.IsHighSurrogate(text[index]) && index + 1 < text.Length && Char.IsLowSurrogate(text[index + 1]))
                {
                    index++;
                }

                count++;
            }

            return count;
        }

        private static string Plural(long count, string singular, string plural)
        {
            return count == 1 ? singular : plural;
        }

        private static string Describe(JsonElement value)
        {
            string raw = value.GetRawText();
            return raw.Length <= _MaximumMessageValueLength ? raw : raw.Substring(0, _MaximumMessageValueLength) + "...";
        }

        // Returns true or false for a match, or null when the pattern is not a valid regular expression (the keyword
        // is then ignored). timedOut reports a match that exceeded the step budget, which callers treat as a failure.
        private static bool? MatchPattern(string pattern, string input, out bool timedOut)
        {
            timedOut = false;
            McpEcmaRegex? regex = GetRegex(pattern);
            if (regex == null)
            {
                return null;
            }

            long limit = McpEcmaRegex.Budget(input.Length);
            if (_PatternPoolActive) limit = Math.Min(limit, _PatternStepsLeft);
            if (limit <= 0)
            {
                timedOut = true;
                return null;
            }

            bool? matched = regex.IsMatch(input, limit, out long used);
            if (_PatternPoolActive) _PatternStepsLeft -= used;
            if (matched == null)
            {
                timedOut = true;
                return null;
            }

            return matched;
        }

        // JSON Schema patterns are ECMA-262 regular expressions, run with the u-flag semantics JSON Schema recommends by
        // Voltaic's own engine (McpEcmaRegex), so every construct means exactly what it means in ECMA-262.
        private static McpEcmaRegex? GetRegex(string pattern)
        {
            if (_RegexCache.TryGetValue(pattern, out McpEcmaRegex? cached))
            {
                return cached;
            }

            McpEcmaRegex? regex;
            try
            {
                regex = McpEcmaRegex.Compile(pattern);
            }
            catch (ArgumentException)
            {
                regex = null;
            }

            if (_RegexCache.Count >= _MaximumCachedPatterns)
            {
                _RegexCache.Clear();
            }

            _RegexCache[pattern] = regex;
            return regex;
        }

        // JSON equality for enum and const: numbers compare by value (1 equals 1.0), objects ignore member order.
        private static bool JsonEquals(JsonElement left, JsonElement right, int depth)
        {
            if (depth > _MaximumNestingDepth)
            {
                return false;
            }

            if (left.ValueKind != right.ValueKind)
            {
                return false;
            }

            switch (left.ValueKind)
            {
                case JsonValueKind.Number:
                    int? comparison = CompareNumbers(left, right);
                    return comparison.HasValue ? comparison.Value == 0 : String.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal);
                case JsonValueKind.String:
                    return String.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal);
                case JsonValueKind.Array:
                    if (left.GetArrayLength() != right.GetArrayLength()) return false;
                    using (JsonElement.ArrayEnumerator leftItems = left.EnumerateArray())
                    using (JsonElement.ArrayEnumerator rightItems = right.EnumerateArray())
                    {
                        while (leftItems.MoveNext() && rightItems.MoveNext())
                        {
                            if (!JsonEquals(leftItems.Current, rightItems.Current, depth + 1)) return false;
                        }
                    }

                    return true;
                case JsonValueKind.Object:
                    int leftCount = 0;
                    foreach (JsonProperty member in left.EnumerateObject())
                    {
                        leftCount++;
                        if (!right.TryGetProperty(member.Name, out JsonElement other) || !JsonEquals(member.Value, other, depth + 1)) return false;
                    }

                    return leftCount == right.EnumerateObject().Count();
                default:
                    // true, false, and null are equal to themselves.
                    return true;
            }
        }

        // Builds a canonical text form so uniqueItems runs in linear time: sorted member names, numbers by value.
        private static void AppendCanonical(StringBuilder builder, JsonElement value, int depth)
        {
            if (depth > _MaximumNestingDepth)
            {
                builder.Append(value.GetRawText());
                return;
            }

            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    builder.Append('{');
                    foreach (JsonProperty member in value.EnumerateObject().OrderBy(member => member.Name, StringComparer.Ordinal))
                    {
                        builder.Append(member.Name.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(member.Name).Append('=');
                        AppendCanonical(builder, member.Value, depth + 1);
                        builder.Append(',');
                    }

                    builder.Append('}');
                    break;
                case JsonValueKind.Array:
                    builder.Append('[');
                    foreach (JsonElement item in value.EnumerateArray())
                    {
                        AppendCanonical(builder, item, depth + 1);
                        builder.Append(',');
                    }

                    builder.Append(']');
                    break;
                case JsonValueKind.String:
                    string text = value.GetString() ?? String.Empty;
                    builder.Append('s').Append(text.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(text);
                    break;
                case JsonValueKind.Number:
                    builder.Append('n').Append(CanonicalNumber(value));
                    break;
                case JsonValueKind.True:
                    builder.Append('t');
                    break;
                case JsonValueKind.False:
                    builder.Append('f');
                    break;
                default:
                    builder.Append('z');
                    break;
            }
        }

        // The exact value of a number as canonical text, so equal numbers (1, 1.0, 10e-1) compare equal and different
        // ones never do, whatever their precision or range.
        private static string CanonicalNumber(JsonElement value)
        {
            return McpJsonNumber.Parse(value.GetRawText())?.Canonical ?? value.GetRawText();
        }

        #endregion
    }
}
