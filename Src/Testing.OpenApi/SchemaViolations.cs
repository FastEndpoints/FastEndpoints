using System.Text.Json.Nodes;
using Corvus.Text.Json;
using Corvus.Text.Json.RuntimeEvaluator;
using JsonElement = System.Text.Json.JsonElement;
using JsonValueKind = System.Text.Json.JsonValueKind;
using static FastEndpoints.Testing.ResponseContractException;

namespace FastEndpoints.Testing;

static class SchemaViolations
{
    internal static ResponseContractException CreateViolation(JsonSchemaEvaluator evaluator, JsonObject bundle, byte[] bytes, JsonElement body, bool skipDetails)
    {
        var errors = new List<ResponseContractViolation>();
        var truncated = skipDetails;
        if (!skipDetails)
        {
            using var results = JsonSchemaResultsCollector.Create(JsonSchemaResultsLevel.Detailed);
            evaluator.Evaluate(bytes, results);
            foreach (var result in results.EnumerateResults())
            {
                if (result.IsMatch)
                    continue;

                var location = result.GetSchemaEvaluationLocationText();
                var keyword = location[(location.LastIndexOf('/') + 1)..];
                if (keyword is not ("type" or "required" or "const" or "enum" or "oneOf" or "anyOf" or "allOf" or "not" or "pattern" or
                                    "maximum" or "minimum" or "exclusiveMinimum" or "exclusiveMaximum" or "multipleOf" or "minLength" or "maxLength" or
                                    "additionalProperties" or "unevaluatedProperties" or "minProperties" or "maxProperties" or "dependentRequired" or
                                    "uniqueItems" or "items" or "minItems" or "maxItems" or "contains" or "minContains" or "maxContains" or "unevaluatedItems"))
                    continue;

                var path = result.GetEvaluationLocationText().Split('/');
                if (path[^1] != keyword || IsSchemaMember(path, out var propertyName))
                    continue;

                if (errors.Count == 10)
                {
                    truncated = true;
                    break;
                }

                var pointer = SafePointer(result.GetDocumentEvaluationLocationText(), path, body, out var actual);
                var detail = keyword switch
                {
                    "type" => $"expected {Expected(bundle, location)}, received {(propertyName ? "string" : actual)}",
                    "required" => "property missing",
                    _ => "constraint failed"
                };
                errors.Add(new(pointer, keyword, detail));
            }
        }

        if (errors.Count == 0)
            errors.Add(new("", "schema", "value failed validation"));

        errors.Sort((x, y) => x.Pointer == y.Pointer ? string.CompareOrdinal(x.Keyword, y.Keyword) : string.CompareOrdinal(x.Pointer, y.Pointer));
        return new(ResponseContractFailure.SchemaViolation, "Response contract violation", errors: errors, truncated: truncated);
    }

    static string Expected(JsonObject bundle, string location)
    {
        JsonNode? current = bundle;
        foreach (var part in location.Split('/').Skip(1))
        {
            var key = OpenApiDocumentRules.Unescape(part);
            current = current is JsonArray array && int.TryParse(key, out var index) ? array[index] : current?[key];
        }

        return Safe(current is JsonArray types ? string.Join(" or ", types) : current?.ToString() ?? "declared type");
    }

    // A schema map entry can itself be named "required" or "type". Only report actual keywords.
    static bool IsSchemaMember(string[] path, out bool propertyName)
    {
        propertyName = false;
        for (var i = 1; i < path.Length; i = NextKeywordIndex(path, i))
        {
            if (path[i] == "propertyNames")
                propertyName = true;
            if (i == path.Length - 2 && HasMemberName(path[i]))
                return true;
        }

        return false;
    }

    static bool HasMemberName(string keyword)
        => keyword is "properties" or "patternProperties" or "dependentSchemas";

    static int NextKeywordIndex(string[] path, int index)
        => index + (index < path.Length && HasMemberName(path[index]) ? 2 : 1);

    static string SafePointer(string pointer, string[] path, JsonElement instance, out string actual)
    {
        var parts = pointer.Split('/');
        var step = 1;
        for (var i = 1; i < parts.Length; i++)
        {
            var name = OpenApiDocumentRules.Unescape(parts[i]);
            if (instance.ValueKind == JsonValueKind.Array && int.TryParse(name, out var index) && (uint)index < instance.GetArrayLength())
            {
                instance = instance[index];
                continue;
            }

            while (step < path.Length && path[step] is not ("properties" or "additionalProperties" or "patternProperties" or "unevaluatedProperties" or "required"))
                step = NextKeywordIndex(path, step);

            var known = step < path.Length && (path[step] == "required" || path[step] == "properties" && path.ElementAtOrDefault(step + 1) == parts[i]);
            step = NextKeywordIndex(path, step);
            if (!known)
                parts[i] = "*";

            if (instance.ValueKind != JsonValueKind.Object || !instance.TryGetProperty(name, out instance))
                instance = default;
        }

        actual = instance.ValueKind is JsonValueKind.True or JsonValueKind.False ? "boolean" : instance.ValueKind.ToString().ToLowerInvariant();

        return Safe(string.Join('/', parts));
    }
}
