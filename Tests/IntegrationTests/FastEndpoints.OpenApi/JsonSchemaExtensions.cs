namespace OpenApi;

static class JsonSchemaExtensions
{
    internal static JsonNode ResolveSchema(this JsonNode document, JsonNode schema)
        => schema["$ref"]?.GetValue<string>() is { } reference
               ? document["components"]!["schemas"]![reference.Split('/')[^1]]!
               : schema;

    internal static JsonNode ResolveJsonRequestSchema(this JsonNode document, string path, string method)
        => document.ResolveSchema(document["paths"]![path]![method]!["requestBody"]!["content"]!["application/json"]!["schema"]!);
}
