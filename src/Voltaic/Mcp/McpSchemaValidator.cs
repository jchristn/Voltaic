namespace Voltaic.Mcp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using Voltaic.Core;

    /// <summary>
    /// Validates JSON values (tool arguments and structured tool output) against a JSON Schema, operating
    /// directly on <see cref="JsonElement"/>, in the schema's declared dialect: JSON Schema 2020-12 (the default when
    /// <c>$schema</c> is absent) or draft-07. Both dialects: <c>type</c>, <c>enum</c>, <c>const</c>,
    /// <c>properties</c>, <c>required</c>, <c>additionalProperties</c>, <c>patternProperties</c>,
    /// <c>propertyNames</c>, <c>minProperties</c>, <c>maxProperties</c>, <c>items</c>, <c>contains</c>,
    /// <c>minItems</c>, <c>maxItems</c>, <c>uniqueItems</c>, <c>minLength</c>, <c>maxLength</c>, <c>pattern</c>
    /// (ECMA-262), <c>minimum</c>, <c>maximum</c>, <c>exclusiveMinimum</c>, <c>exclusiveMaximum</c>,
    /// <c>multipleOf</c>, <c>allOf</c>, <c>anyOf</c>, <c>oneOf</c>, <c>not</c>, <c>if</c>/<c>then</c>/<c>else</c>,
    /// <c>$ref</c>, and boolean schemas. 2020-12 only: <c>prefixItems</c>, <c>dependentRequired</c>,
    /// <c>dependentSchemas</c>, <c>minContains</c>, <c>maxContains</c>, <c>unevaluatedProperties</c>,
    /// <c>unevaluatedItems</c>, <c>$anchor</c>, <c>$dynamicAnchor</c>, and <c>$dynamicRef</c> (dynamic scope).
    /// draft-07 only: the array form of <c>items</c> with <c>additionalItems</c>, <c>dependencies</c>, fragment
    /// <c>$id</c> anchors, and <c>$ref</c> overriding its sibling keywords. References resolve within the resource
    /// they appear in (a subschema with its own <c>$id</c> starts a resource). Another dialect, or a reference that
    /// cannot be resolved within the schema, is reported as an error rather than validated permissively. Annotation
    /// keywords (such as <c>format</c>, <c>description</c>, or <c>x-mcp-header</c>) are ignored, and a malformed
    /// keyword is ignored on its own without disabling the rest of the schema.
    /// Thread safety: all members are safe for concurrent use.
    /// </summary>
    internal static partial class McpSchemaValidator
    {
        private static readonly int _MaximumNestingDepth = 512;
        private static readonly int _MaximumCompositionDepth = 64;
        private static readonly int _EvaluationBudget = 1000000;

        // The pattern steps left for the validation running on this thread (validation is synchronous). All the
        // pattern matches of one validation share one budget, sized by the whole value, so a value split into many
        // strings costs no more than one string of the same size.
        [ThreadStatic]
        private static long _PatternStepsLeft;

        [ThreadStatic]
        private static bool _PatternPoolActive;
        private static readonly int _MaximumCachedPatterns = 512;
        private static readonly int _MaximumMessageValueLength = 200;
        private static readonly JsonDocumentOptions _DocumentOptions = new JsonDocumentOptions { MaxDepth = 256 };
        private static readonly JsonElement _EmptyObject = CreateEmptyObject();
        private static readonly ConcurrentDictionary<string, McpEcmaRegex?> _RegexCache = new ConcurrentDictionary<string, McpEcmaRegex?>(StringComparer.Ordinal);
        private static readonly string[] _KnownTypes = new[] { "object", "array", "string", "number", "integer", "boolean", "null" };

        /// <summary>
        /// Validates a value's raw JSON against a schema, throwing an
        /// <see cref="McpProtocolException"/> validation error on the first violation. An absent value
        /// (null or blank JSON) is validated as an empty object when the schema allows objects, and is otherwise
        /// reported as required.
        /// </summary>
        /// <param name="schema">The schema: a <see cref="JsonElement"/>, a JSON string, or any serializable object; null skips validation.</param>
        /// <param name="valueJson">The raw JSON of the value, or null when the value is absent.</param>
        /// <param name="context">A human-readable context prefix for error messages, such as <c>Tool 'x' arguments</c>.</param>
        /// <exception cref="McpProtocolException">Thrown when validation fails; the message names the failing path.</exception>
        public static void Validate(object? schema, string? valueJson, string context)
        {
            if (schema == null)
            {
                return;
            }

            string path = String.IsNullOrEmpty(context) ? "Value" : context;

            if (!TryGetSchemaElement(schema, out JsonElement root))
            {
                return;
            }

            if (root.ValueKind != JsonValueKind.Object && root.ValueKind != JsonValueKind.True && root.ValueKind != JsonValueKind.False)
            {
                // A schema that is not an object or a boolean has no keywords to enforce.
                return;
            }

            McpSchemaDocument document = new McpSchemaDocument(root);
            string? schemaProblem = Check(document);
            if (schemaProblem != null)
            {
                throw McpProtocolException.ValidationError($"{path} cannot be validated: {schemaProblem}");
            }

            int budget = _EvaluationBudget;
            string? error;

            long previousSteps = _PatternStepsLeft;
            bool previousActive = _PatternPoolActive;
            _PatternPoolActive = true;
            _PatternStepsLeft = McpEcmaRegex.Budget(valueJson?.Length ?? 0);
            try
            {
                if (String.IsNullOrWhiteSpace(valueJson))
                {
                    if (!AllowsObject(root))
                    {
                        throw McpProtocolException.ValidationError($"{path} is required.");
                    }

                    error = Evaluate(root, _EmptyObject, path, document, 0, 0, ref budget);
                }
                else
                {
                    JsonDocument parsed;
                    try
                    {
                        parsed = JsonDocument.Parse(valueJson!, _DocumentOptions);
                    }
                    catch (JsonException)
                    {
                        throw McpProtocolException.ValidationError($"{path} is not valid JSON.");
                    }

                    using (parsed)
                    {
                        try
                        {
                            error = Evaluate(root, parsed.RootElement, path, document, 0, 0, ref budget);
                        }
                        catch (InvalidOperationException)
                        {
                            // A string or property name with an unpaired UTF-16 surrogate is not valid Unicode (I-JSON forbids
                            // it) and cannot be read as text, so the value is rejected as invalid input.
                            throw McpProtocolException.ValidationError($"{path} contains a string with an unpaired UTF-16 surrogate, which is not valid Unicode.");
                        }
                    }
                }

            }
            finally
            {
                _PatternStepsLeft = previousSteps;
                _PatternPoolActive = previousActive;
            }

            if (budget < 0)
            {
                // Exhausting the budget or the depth bound inside a negating keyword (not, oneOf) must never turn into
                // a pass, so an aborted evaluation always rejects.
                throw McpProtocolException.ValidationError($"{path} is too complex or too deeply nested to validate against the schema.");
            }

            if (error != null)
            {
                throw McpProtocolException.ValidationError(error);
            }
        }

        /// <summary>
        /// Checks that a schema can be validated as written: its <c>$schema</c> dialect is supported (JSON Schema
        /// 2020-12, the default, or draft-07), it is well formed for that dialect (known keywords have values of the
        /// right type, <c>type</c> names are JSON Schema types, patterns are regular expressions, and subschemas are
        /// objects or booleans), and every <c>$ref</c> and <c>$dynamicRef</c> resolves within it. Unknown keywords are
        /// ignored. Returns a description of the first problem, or null when the schema is usable. Thread-safe.
        /// </summary>
        /// <param name="schema">The schema: a <see cref="JsonElement"/>, a JSON string, or any serializable object.</param>
        public static string? CheckSchema(object? schema)
        {
            if (schema == null || !TryGetSchemaElement(schema, out JsonElement root)) return null;
            if (root.ValueKind != JsonValueKind.Object) return null;
            return Check(new McpSchemaDocument(root));
        }

        private static string? Check(McpSchemaDocument document)
        {
            string? dialect = document.Dialect;
            if (!McpSchemaDocument.IsSupportedDialect(dialect))
            {
                return $"the JSON Schema dialect '{dialect}' is not supported (supported: {McpSchemaDocument.Draft202012}, the default, and draft-07).";
            }

            if (document.UnsupportedEmbeddedDialect != null)
            {
                return $"the JSON Schema dialect '{document.UnsupportedEmbeddedDialect}' of an embedded resource is not supported (supported: {McpSchemaDocument.Draft202012}, the default, and draft-07).";
            }

            string? malformed = McpSchemaKeywords.FindMalformed(document.Root, "#", document.IsDraft07, pattern => GetRegex(pattern) != null, 0);
            if (malformed != null)
            {
                return malformed;
            }

            string? unresolved = document.FindUnresolvedReference();
            if (unresolved != null)
            {
                return $"the reference '{unresolved}' cannot be resolved within the schema; external references are not supported.";
            }

            return null;
        }

        private static bool TryGetSchemaElement(object schema, out JsonElement root)
        {
            root = default;
            try
            {
                if (schema is JsonElement element)
                {
                    root = element;
                    return true;
                }

                if (schema is string text)
                {
                    using (JsonDocument parsed = JsonDocument.Parse(text, _DocumentOptions))
                    {
                        root = parsed.RootElement.Clone();
                    }

                    return true;
                }

                root = VoltaicJsonSerializer.SerializeToElement(schema);
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
            catch (NotSupportedException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private static JsonElement CreateEmptyObject()
        {
            using (JsonDocument document = JsonDocument.Parse("{}"))
            {
                return document.RootElement.Clone();
            }
        }

        // An absent value is treated as an empty object unless the root schema names types that exclude objects.
        private static bool AllowsObject(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out JsonElement type))
            {
                return true;
            }

            List<string> names = ReadTypeNames(type);
            return names.Count == 0 || names.Contains("object");
        }

        private static string? Evaluate(JsonElement schema, JsonElement instance, string path, McpSchemaDocument root, int depth, int chain, ref int budget, McpSchemaEvaluated? evaluated = null)
        {
            if (budget < 0)
            {
                return $"{path} is too complex to validate against the schema.";
            }

            budget--;

            if (depth > _MaximumNestingDepth || chain > _MaximumCompositionDepth)
            {
                budget = -1;
                return $"{path} is nested too deeply to validate against the schema.";
            }

            if (schema.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            if (schema.ValueKind == JsonValueKind.False)
            {
                return $"{path} is not allowed by the schema.";
            }

            if (schema.ValueKind != JsonValueKind.Object)
            {
                // A malformed subschema (for example a number) has nothing to enforce.
                return null;
            }

            // A subschema with its own $id is a resource: it becomes the base for references and joins the dynamic scope.
            bool entered = root.Enter(schema);
            try
            {
                return EvaluateKeywords(schema, instance, path, root, depth, chain, ref budget, evaluated);
            }
            finally
            {
                if (entered) root.Exit();
            }
        }

        private static string? EvaluateKeywords(JsonElement schema, JsonElement instance, string path, McpSchemaDocument root, int depth, int chain, ref int budget, McpSchemaEvaluated? evaluated)
        {
            // Properties and items this schema's keywords evaluated, for unevaluatedProperties and unevaluatedItems.
            McpSchemaEvaluated local = new McpSchemaEvaluated();

            string? error = CheckReference(schema, instance, path, root, depth, chain, ref budget, local);
            if (error != null) return error;

            // draft-07: a schema with $ref is only that reference; its other keywords are ignored.
            if (root.IsDraft07 && schema.TryGetProperty("$ref", out JsonElement _))
            {
                evaluated?.Merge(local);
                return null;
            }

            error = CheckType(schema, instance, path);
            if (error != null) return error;

            // A number whose exponent is too long to compare exactly is rejected rather than let past numeric keywords.
            if (instance.ValueKind == JsonValueKind.Number && McpJsonNumber.Parse(instance.GetRawText()) == null)
            {
                return $"{path} is a number with an exponent longer than {McpJsonNumber.MaxExponentDigits} digits, which is not supported.";
            }

            error = CheckEnumAndConst(schema, instance, path);
            if (error != null) return error;

            switch (instance.ValueKind)
            {
                case JsonValueKind.Object:
                    error = CheckObject(schema, instance, path, root, depth, chain, ref budget, local);
                    break;
                case JsonValueKind.Array:
                    error = CheckArray(schema, instance, path, root, depth, ref budget, local);
                    break;
                case JsonValueKind.String:
                    error = CheckString(schema, instance, path, ref budget);
                    break;
                case JsonValueKind.Number:
                    error = CheckNumber(schema, instance, path);
                    break;
            }

            if (error != null) return error;

            error = CheckComposition(schema, instance, path, root, depth, chain, ref budget, local);
            if (error != null) return error;

            error = CheckUnevaluated(schema, instance, path, root, depth, ref budget, local);
            if (error != null) return error;

            evaluated?.Merge(local);
            return null;
        }

        // unevaluatedProperties and unevaluatedItems apply to what no other keyword of this schema (including its
        // in-place subschemas that passed) evaluated.
        private static string? CheckUnevaluated(JsonElement schema, JsonElement instance, string path, McpSchemaDocument root, int depth, ref int budget, McpSchemaEvaluated local)
        {
            // unevaluatedProperties and unevaluatedItems are 2019-09/2020-12 keywords, not draft-07 ones.
            if (root.IsDraft07) return null;

            if (instance.ValueKind == JsonValueKind.Object && schema.TryGetProperty("unevaluatedProperties", out JsonElement unevaluatedProperties) && IsSchema(unevaluatedProperties))
            {
                foreach (JsonProperty member in instance.EnumerateObject())
                {
                    if (local.Properties.Contains(member.Name)) continue;
                    if (unevaluatedProperties.ValueKind == JsonValueKind.False)
                    {
                        return $"{path} has unexpected property '{member.Name}'; the schema does not allow unevaluated properties.";
                    }

                    string? error = Evaluate(unevaluatedProperties, member.Value, $"{path}.{member.Name}", root, depth + 1, 0, ref budget);
                    if (error != null) return error;
                    local.Properties.Add(member.Name);
                }
            }

            if (instance.ValueKind == JsonValueKind.Array && schema.TryGetProperty("unevaluatedItems", out JsonElement unevaluatedItems) && IsSchema(unevaluatedItems))
            {
                int index = 0;
                foreach (JsonElement item in instance.EnumerateArray())
                {
                    if (!local.Items.Contains(index))
                    {
                        if (unevaluatedItems.ValueKind == JsonValueKind.False)
                        {
                            return $"{path}[{index}] is not allowed; the schema does not allow unevaluated items.";
                        }

                        string? error = Evaluate(unevaluatedItems, item, $"{path}[{index}]", root, depth + 1, 0, ref budget);
                        if (error != null) return error;
                        local.Items.Add(index);
                    }

                    index++;
                }
            }

            return null;
        }
    }
}
