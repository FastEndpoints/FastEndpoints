using System.Text.Json;
using System.Text.RegularExpressions;
using Corvus.Text.Json.RuntimeEvaluator;

namespace FastEndpoints.Testing;

static class OpenApiDocumentRules
{
    internal static JsonSchemaEvaluatorOptions EvaluatorOptions => new()
    {
        DefaultDialect = JsonSchemaDialect.Draft202012,
        AssertFormat = false,
        CodeGeneration = JsonSchemaCodeGeneration.Disabled,
        RegexMatchTimeout = TimeSpan.FromMilliseconds(50)
    };

    internal static void CheckDialect(string? dialect)
    {
        if (dialect is not ("https://spec.openapis.org/oas/3.1/dialect/base" or "https://spec.openapis.org/oas/3.2/dialect/base" or
                                         "https://json-schema.org/draft/2020-12/schema"))
            throw ResponseContractException.Unsupported("Use the OpenAPI base dialect or JSON Schema Draft 2020-12.");
    }

    internal static string[] Pointer(JsonElement reference, string kind)
    {
        var text = reference.GetString();
        if (text is null || !text.StartsWith('#') || text.Length > 2048 || Regex.IsMatch(text, "%(?![0-9A-Fa-f]{2})"))
            throw ResponseContractException.Unsupported("Only local JSON Pointer references to the correct component kind are supported.");

        var pointer = Uri.UnescapeDataString(text[1..]);
        if (!pointer.StartsWith("/components/" + kind + "/", StringComparison.Ordinal))
            throw ResponseContractException.Unsupported("Expected a reference to a component of the correct kind.");
        if (Regex.IsMatch(pointer, "~(?![01])") || pointer.Contains('\uFFFD'))
            throw ResponseContractException.Unsupported("Invalid JSON Pointer escaping.");

        return pointer[1..].Split('/').Select(Unescape).ToArray();
    }

    internal static string Unescape(string part) => part.Replace("~1", "/").Replace("~0", "~");
}
