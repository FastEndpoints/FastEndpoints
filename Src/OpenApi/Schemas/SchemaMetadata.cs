using Microsoft.OpenApi;

namespace FastEndpoints.OpenApi;

static class SchemaMetadata
{
    internal const string SchemaId = "x-schema-id";
    internal const string IsNullableProperty = "x-is-nullable-property";
    internal const string RefDescription = "x-ref-description";
    internal const string RefExample = "x-ref-example";

    internal static bool HasSchemaId(OpenApiSchema schema)
        => schema.Metadata?.TryGetValue(SchemaId, out var id) is true && id is string { Length: > 0 };

    internal static Type? GetPatchValueType(Type type)
        => type.IsPatch() ? type.GetGenericArguments()[0] : null;
}
