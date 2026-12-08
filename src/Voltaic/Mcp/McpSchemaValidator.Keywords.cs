namespace Voltaic.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using Voltaic.Core;

    internal static partial class McpSchemaValidator
    {
        #region Keywords

        private static string? CheckReference(JsonElement schema, JsonElement instance, string path, McpSchemaDocument root, int depth, int chain, ref int budget, McpSchemaEvaluated local)
        {
            if (schema.TryGetProperty("$ref", out JsonElement reference) && reference.ValueKind == JsonValueKind.String)
            {
                // An unresolvable reference fails validation instead of being treated as permissive.
                if (!root.TryResolve(reference.GetString(), out JsonElement target, out McpSchemaResource? resource))
                {
                    return $"{path} cannot be validated: the schema reference '{reference.GetString()}' cannot be resolved.";
                }

                string? error = EvaluateIn(resource, target, instance, path, root, depth + 1, chain + 1, ref budget, local);
                if (error != null) return error;
            }

            if (!root.IsDraft07 && schema.TryGetProperty("$dynamicRef", out JsonElement dynamicReference) && dynamicReference.ValueKind == JsonValueKind.String)
            {
                if (!root.TryResolveDynamic(dynamicReference.GetString(), out JsonElement target, out McpSchemaResource? resource))
                {
                    return $"{path} cannot be validated: the schema reference '{dynamicReference.GetString()}' cannot be resolved.";
                }

                string? error = EvaluateIn(resource, target, instance, path, root, depth + 1, chain + 1, ref budget, local);
                if (error != null) return error;
            }

            return null;
        }

        // Evaluates a reference target within the resource it belongs to, so its own references resolve there.
        private static string? EvaluateIn(McpSchemaResource? resource, JsonElement target, JsonElement instance, string path, McpSchemaDocument root, int depth, int chain, ref int budget, McpSchemaEvaluated local)
        {
            if (resource == null) return Evaluate(target, instance, path, root, depth, chain, ref budget, local);
            root.Enter(resource);
            try
            {
                return Evaluate(target, instance, path, root, depth, chain, ref budget, local);
            }
            finally
            {
                root.Exit();
            }
        }

        private static string? CheckType(JsonElement schema, JsonElement instance, string path)
        {
            if (!schema.TryGetProperty("type", out JsonElement type))
            {
                return null;
            }

            List<string> names = ReadTypeNames(type);
            if (names.Count == 0)
            {
                return null;
            }

            if (names.Any(name => TypeMatches(name, instance)))
            {
                return null;
            }

            return $"{path} must be a JSON {String.Join(" or ", names)}.";
        }

        private static string? CheckEnumAndConst(JsonElement schema, JsonElement instance, string path)
        {
            if (schema.TryGetProperty("enum", out JsonElement allowed) && allowed.ValueKind == JsonValueKind.Array)
            {
                bool found = false;
                foreach (JsonElement candidate in allowed.EnumerateArray())
                {
                    if (JsonEquals(candidate, instance, 0))
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    return $"{path} must be one of the allowed values: {Describe(allowed)}.";
                }
            }

            if (schema.TryGetProperty("const", out JsonElement constant) && !JsonEquals(constant, instance, 0))
            {
                return $"{path} must be exactly {Describe(constant)}.";
            }

            return null;
        }

        private static string? CheckObject(JsonElement schema, JsonElement instance, string path, McpSchemaDocument root, int depth, int chain, ref int budget, McpSchemaEvaluated local)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            int memberCount = 0;
            foreach (JsonProperty member in instance.EnumerateObject())
            {
                names.Add(member.Name);
                memberCount++;
            }

            if (schema.TryGetProperty("required", out JsonElement required) && required.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement requiredName in required.EnumerateArray())
                {
                    if (requiredName.ValueKind != JsonValueKind.String) continue;
                    string? name = requiredName.GetString();
                    if (name == null) continue;

                    if (!names.Contains(name))
                    {
                        return $"{path} is missing required property '{name}'.";
                    }
                }
            }

            if (TryGetCount(schema, "minProperties", out long minProperties) && memberCount < minProperties)
            {
                return $"{path} must have at least {minProperties} {Plural(minProperties, "property", "properties")}.";
            }

            if (TryGetCount(schema, "maxProperties", out long maxProperties) && memberCount > maxProperties)
            {
                return $"{path} must have at most {maxProperties} {Plural(maxProperties, "property", "properties")}.";
            }

            if (!root.IsDraft07 && schema.TryGetProperty("dependentRequired", out JsonElement dependentRequired) && dependentRequired.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty dependency in dependentRequired.EnumerateObject())
                {
                    if (!names.Contains(dependency.Name) || dependency.Value.ValueKind != JsonValueKind.Array) continue;

                    foreach (JsonElement dependent in dependency.Value.EnumerateArray())
                    {
                        if (dependent.ValueKind != JsonValueKind.String) continue;
                        string? dependentName = dependent.GetString();
                        if (dependentName != null && !names.Contains(dependentName))
                        {
                            return $"{path} has property '{dependency.Name}', which requires property '{dependentName}'.";
                        }
                    }
                }
            }

            if (!root.IsDraft07 && schema.TryGetProperty("dependentSchemas", out JsonElement dependentSchemas) && dependentSchemas.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty dependency in dependentSchemas.EnumerateObject())
                {
                    if (!names.Contains(dependency.Name)) continue;

                    string? error = Evaluate(dependency.Value, instance, path, root, depth + 1, chain + 1, ref budget, local);
                    if (error != null) return error;
                }
            }

            // draft-07 dependencies: an array lists required properties, a schema applies to the whole object.
            if (root.IsDraft07 && schema.TryGetProperty("dependencies", out JsonElement dependencies) && dependencies.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty dependency in dependencies.EnumerateObject())
                {
                    if (!names.Contains(dependency.Name)) continue;
                    if (dependency.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement dependent in dependency.Value.EnumerateArray())
                        {
                            if (dependent.ValueKind != JsonValueKind.String) continue;
                            string? dependentName = dependent.GetString();
                            if (dependentName != null && !names.Contains(dependentName))
                            {
                                return $"{path} has property '{dependency.Name}', which requires property '{dependentName}'.";
                            }
                        }
                    }
                    else if (IsSchema(dependency.Value))
                    {
                        string? error = Evaluate(dependency.Value, instance, path, root, depth + 1, chain + 1, ref budget, local);
                        if (error != null) return error;
                    }
                }
            }

            bool hasProperties = schema.TryGetProperty("properties", out JsonElement properties) && properties.ValueKind == JsonValueKind.Object;
            bool hasPatterns = schema.TryGetProperty("patternProperties", out JsonElement patterns) && patterns.ValueKind == JsonValueKind.Object;
            bool hasAdditional = schema.TryGetProperty("additionalProperties", out JsonElement additional)
                && (additional.ValueKind == JsonValueKind.Object || additional.ValueKind == JsonValueKind.False || additional.ValueKind == JsonValueKind.True);
            bool hasPropertyNames = schema.TryGetProperty("propertyNames", out JsonElement propertyNames)
                && (propertyNames.ValueKind == JsonValueKind.Object || propertyNames.ValueKind == JsonValueKind.False || propertyNames.ValueKind == JsonValueKind.True);

            if (!hasProperties && !hasPatterns && !hasAdditional && !hasPropertyNames)
            {
                return null;
            }

            foreach (JsonProperty member in instance.EnumerateObject())
            {
                string memberPath = $"{path}.{member.Name}";

                if (hasPropertyNames)
                {
                    JsonElement nameElement = VoltaicJsonSerializer.SerializeToElement(member.Name);
                    string? nameError = Evaluate(propertyNames, nameElement, $"{path} property name '{member.Name}'", root, depth + 1, 0, ref budget);
                    if (nameError != null) return nameError;
                }

                bool declared = false;
                if (hasProperties && properties.TryGetProperty(member.Name, out JsonElement propertySchema))
                {
                    declared = true;
                    local.Properties.Add(member.Name);
                    string? error = Evaluate(propertySchema, member.Value, memberPath, root, depth + 1, 0, ref budget);
                    if (error != null) return error;
                }

                bool matchedPattern = false;
                if (hasPatterns)
                {
                    foreach (JsonProperty pattern in patterns.EnumerateObject())
                    {
                        bool? matched = MatchPattern(pattern.Name, member.Name, out bool timedOut);
                        if (timedOut)
                        {
                            budget = -1;
                            return $"{memberPath} could not be checked against the property name pattern '{pattern.Name}' in time.";
                        }

                        if (matched != true) continue;

                        matchedPattern = true;
                        local.Properties.Add(member.Name);
                        string? error = Evaluate(pattern.Value, member.Value, memberPath, root, depth + 1, 0, ref budget);
                        if (error != null) return error;
                    }
                }

                if (declared || matchedPattern || !hasAdditional)
                {
                    continue;
                }

                local.Properties.Add(member.Name);

                if (additional.ValueKind == JsonValueKind.False)
                {
                    return $"{path} has unexpected property '{member.Name}'; the schema does not allow additional properties.";
                }

                if (additional.ValueKind == JsonValueKind.Object)
                {
                    string? error = Evaluate(additional, member.Value, memberPath, root, depth + 1, 0, ref budget);
                    if (error != null) return error;
                }
            }

            return null;
        }

        private static string? CheckArray(JsonElement schema, JsonElement instance, string path, McpSchemaDocument root, int depth, ref int budget, McpSchemaEvaluated local)
        {
            int length = instance.GetArrayLength();

            if (TryGetCount(schema, "minItems", out long minItems) && length < minItems)
            {
                return $"{path} must contain at least {minItems} {Plural(minItems, "item", "items")}.";
            }

            if (TryGetCount(schema, "maxItems", out long maxItems) && length > maxItems)
            {
                return $"{path} must contain at most {maxItems} {Plural(maxItems, "item", "items")}.";
            }

            if (schema.TryGetProperty("uniqueItems", out JsonElement unique) && unique.ValueKind == JsonValueKind.True && length > 1)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                int index = 0;
                foreach (JsonElement item in instance.EnumerateArray())
                {
                    StringBuilder canonical = new StringBuilder();
                    AppendCanonical(canonical, item, 0);
                    if (!seen.Add(canonical.ToString()))
                    {
                        return $"{path} must not contain duplicate items; {path}[{index}] repeats an earlier item.";
                    }

                    index++;
                }
            }

            // Positional schemas: prefixItems (2020-12), or the array form of items with additionalItems (draft-07).
            JsonElement positional = default;
            bool hasPositional = false;
            JsonElement rest = default;
            bool hasRest = false;

            if (!root.IsDraft07 && schema.TryGetProperty("prefixItems", out JsonElement prefixItems) && prefixItems.ValueKind == JsonValueKind.Array)
            {
                positional = prefixItems;
                hasPositional = true;
            }

            if (schema.TryGetProperty("items", out JsonElement items))
            {
                if (items.ValueKind == JsonValueKind.Array)
                {
                    if (root.IsDraft07 && !hasPositional)
                    {
                        positional = items;
                        hasPositional = true;
                        if (schema.TryGetProperty("additionalItems", out JsonElement additionalItems) && IsSchema(additionalItems))
                        {
                            rest = additionalItems;
                            hasRest = true;
                        }
                    }
                }
                else if (IsSchema(items))
                {
                    rest = items;
                    hasRest = true;
                }
            }

            int positionalCount = hasPositional ? positional.GetArrayLength() : 0;

            if (hasPositional || hasRest)
            {
                int index = 0;
                foreach (JsonElement item in instance.EnumerateArray())
                {
                    string? error = null;
                    if (index < positionalCount)
                    {
                        local.Items.Add(index);
                        error = Evaluate(positional[index], item, $"{path}[{index}]", root, depth + 1, 0, ref budget);
                    }
                    else if (hasRest)
                    {
                        local.Items.Add(index);
                        if (rest.ValueKind == JsonValueKind.False)
                        {
                            return $"{path} must contain at most {positionalCount} {Plural(positionalCount, "item", "items")}.";
                        }

                        error = Evaluate(rest, item, $"{path}[{index}]", root, depth + 1, 0, ref budget);
                    }

                    if (error != null) return error;
                    index++;
                }
            }

            if (schema.TryGetProperty("contains", out JsonElement contains) && IsSchema(contains))
            {
                // minContains and maxContains are 2019-09/2020-12 keywords.
                long minContains = 1;
                if (!root.IsDraft07 && TryGetCount(schema, "minContains", out long configuredMin)) minContains = configuredMin;
                long maxContains = 0;
                bool hasMaxContains = !root.IsDraft07 && TryGetCount(schema, "maxContains", out maxContains);

                long matches = 0;
                int index = 0;
                foreach (JsonElement item in instance.EnumerateArray())
                {
                    if (Evaluate(contains, item, $"{path}[{index}]", root, depth + 1, 0, ref budget) == null)
                    {
                        matches++;
                        local.Items.Add(index);
                    }

                    index++;
                }

                if (matches < minContains)
                {
                    return $"{path} must contain at least {minContains} {Plural(minContains, "item", "items")} matching the 'contains' schema.";
                }

                if (hasMaxContains && matches > maxContains)
                {
                    return $"{path} must contain at most {maxContains} {Plural(maxContains, "item", "items")} matching the 'contains' schema.";
                }
            }

            return null;
        }

        private static string? CheckString(JsonElement schema, JsonElement instance, string path, ref int budget)
        {
            string text = instance.GetString() ?? String.Empty;
            bool hasMin = TryGetCount(schema, "minLength", out long minLength);
            bool hasMax = TryGetCount(schema, "maxLength", out long maxLength);

            if (hasMin || hasMax)
            {
                long length = CountCodePoints(text);
                if (hasMin && length < minLength)
                {
                    return $"{path} must be at least {minLength} {Plural(minLength, "character", "characters")} long.";
                }

                if (hasMax && length > maxLength)
                {
                    return $"{path} must be at most {maxLength} {Plural(maxLength, "character", "characters")} long.";
                }
            }

            if (schema.TryGetProperty("pattern", out JsonElement pattern) && pattern.ValueKind == JsonValueKind.String)
            {
                string patternText = pattern.GetString() ?? String.Empty;
                bool? matched = MatchPattern(patternText, text, out bool timedOut);
                if (timedOut)
                {
                    // An aborted match aborts the whole evaluation, so a negating keyword can never turn it into a pass.
                    budget = -1;
                    return $"{path} could not be checked against the pattern '{patternText}' in time.";
                }

                if (matched == false)
                {
                    return $"{path} must match the pattern '{patternText}'.";
                }
            }

            return null;
        }

        private static string? CheckNumber(JsonElement schema, JsonElement instance, string path)
        {
            // exclusiveMinimum and exclusiveMaximum are numbers in draft-07 and 2020-12 (the boolean form is draft-04).
            schema.TryGetProperty("exclusiveMinimum", out JsonElement exclusiveMinimum);
            schema.TryGetProperty("exclusiveMaximum", out JsonElement exclusiveMaximum);

            if (schema.TryGetProperty("minimum", out JsonElement minimum) && minimum.ValueKind == JsonValueKind.Number)
            {
                int? comparison = CompareNumbers(instance, minimum);
                if (comparison < 0)
                {
                    return $"{path} must be greater than or equal to {minimum.GetRawText()}.";
                }
            }

            if (schema.TryGetProperty("maximum", out JsonElement maximum) && maximum.ValueKind == JsonValueKind.Number)
            {
                int? comparison = CompareNumbers(instance, maximum);
                if (comparison > 0)
                {
                    return $"{path} must be less than or equal to {maximum.GetRawText()}.";
                }
            }

            if (exclusiveMinimum.ValueKind == JsonValueKind.Number)
            {
                int? comparison = CompareNumbers(instance, exclusiveMinimum);
                if (comparison <= 0)
                {
                    return $"{path} must be greater than {exclusiveMinimum.GetRawText()}.";
                }
            }

            if (exclusiveMaximum.ValueKind == JsonValueKind.Number)
            {
                int? comparison = CompareNumbers(instance, exclusiveMaximum);
                if (comparison >= 0)
                {
                    return $"{path} must be less than {exclusiveMaximum.GetRawText()}.";
                }
            }

            if (schema.TryGetProperty("multipleOf", out JsonElement multipleOf) && multipleOf.ValueKind == JsonValueKind.Number)
            {
                bool? isMultiple = IsMultipleOf(instance, multipleOf);
                if (isMultiple == false)
                {
                    return $"{path} must be a multiple of {multipleOf.GetRawText()}.";
                }
            }

            return null;
        }

        private static string? CheckComposition(JsonElement schema, JsonElement instance, string path, McpSchemaDocument root, int depth, int chain, ref int budget, McpSchemaEvaluated local)
        {
            if (schema.TryGetProperty("allOf", out JsonElement allOf) && allOf.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement subschema in allOf.EnumerateArray())
                {
                    string? error = Evaluate(subschema, instance, path, root, depth + 1, chain + 1, ref budget, local);
                    if (error != null) return error;
                }
            }

            if (schema.TryGetProperty("anyOf", out JsonElement anyOf) && anyOf.ValueKind == JsonValueKind.Array && anyOf.GetArrayLength() > 0)
            {
                string? firstError = null;
                bool matched = false;
                // Every passing branch contributes annotations, so all branches are evaluated.
                foreach (JsonElement subschema in anyOf.EnumerateArray())
                {
                    McpSchemaEvaluated branch = new McpSchemaEvaluated();
                    string? error = Evaluate(subschema, instance, path, root, depth + 1, chain + 1, ref budget, branch);
                    if (error == null)
                    {
                        matched = true;
                        local.Merge(branch);
                        continue;
                    }

                    firstError ??= error;
                }

                if (!matched)
                {
                    return $"{path} must match at least one of the 'anyOf' schemas; first mismatch: {firstError}";
                }
            }

            if (schema.TryGetProperty("oneOf", out JsonElement oneOf) && oneOf.ValueKind == JsonValueKind.Array && oneOf.GetArrayLength() > 0)
            {
                string? firstError = null;
                int matches = 0;
                McpSchemaEvaluated? passing = null;
                foreach (JsonElement subschema in oneOf.EnumerateArray())
                {
                    McpSchemaEvaluated branch = new McpSchemaEvaluated();
                    string? error = Evaluate(subschema, instance, path, root, depth + 1, chain + 1, ref budget, branch);
                    if (error == null)
                    {
                        matches++;
                        passing = branch;
                        if (matches > 1) break;
                    }
                    else
                    {
                        firstError ??= error;
                    }
                }

                if (matches == 0)
                {
                    return $"{path} must match exactly one of the 'oneOf' schemas but matches none; first mismatch: {firstError}";
                }

                if (matches > 1)
                {
                    return $"{path} must match exactly one of the 'oneOf' schemas but matches more than one.";
                }

                if (passing != null) local.Merge(passing);
            }

            if (schema.TryGetProperty("not", out JsonElement not) && IsSchema(not))
            {
                if (Evaluate(not, instance, path, root, depth + 1, chain + 1, ref budget) == null)
                {
                    return $"{path} must not match the 'not' schema.";
                }
            }

            if (schema.TryGetProperty("if", out JsonElement condition) && IsSchema(condition))
            {
                McpSchemaEvaluated conditionAnnotations = new McpSchemaEvaluated();
                bool conditionHolds = Evaluate(condition, instance, path, root, depth + 1, chain + 1, ref budget, conditionAnnotations) == null;
                if (conditionHolds) local.Merge(conditionAnnotations);
                string branchName = conditionHolds ? "then" : "else";
                if (schema.TryGetProperty(branchName, out JsonElement branch) && IsSchema(branch))
                {
                    string? error = Evaluate(branch, instance, path, root, depth + 1, chain + 1, ref budget, local);
                    if (error != null) return error;
                }
            }

            return null;
        }

        #endregion
    }
}
