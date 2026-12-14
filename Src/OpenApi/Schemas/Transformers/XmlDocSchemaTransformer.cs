using System.ComponentModel;
using System.Reflection;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace FastEndpoints.OpenApi;

sealed class XmlDocSchemaTransformer : IOpenApiSchemaTransformer
{
    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken ct)
    {
        var isReference = SchemaMetadata.HasSchemaId(schema);

        if (isReference || context.JsonPropertyInfo is null)
        {
            var type = context.JsonTypeInfo.Type;
            var valueType = SchemaMetadata.GetPatchValueType(type) ?? type;
            var typeSummary = XmlDocLookup.GetTypeSummary(valueType.GetUnderlyingType());

            if (typeSummary is not null && string.IsNullOrWhiteSpace(schema.Description))
                schema.Description = typeSummary;
        }

        if (context.JsonPropertyInfo?.AttributeProvider is PropertyInfo propInfo)
        {
            // Replacing the patch wrapper with its value schema drops the original property annotations.
            var description = SchemaMetadata.GetPatchValueType(propInfo.PropertyType) is null
                                  ? null
                                  : propInfo.GetCustomAttribute<DescriptionAttribute>()?.Description;
            var summary = description ?? XmlDocLookup.GetPropertySummary(propInfo);

            if (summary is not null)
            {
                if (isReference)
                    schema.Metadata![SchemaMetadata.RefDescription] = summary;
                else if (string.IsNullOrWhiteSpace(schema.Description))
                    schema.Description = summary;
            }

            if (!isReference && schema.Examples is { Count: > 0 })
                return Task.CompletedTask;

            var example = XmlDocLookup.GetPropertyExample(propInfo);

            if (example is null)
                return Task.CompletedTask;

            var exampleNode = OperationSchemaHelpers.ParseXmlExampleJsonNode(example, preserveRawString: true);

            if (!isReference)
                schema.Examples = [exampleNode!];
            else if (exampleNode is not null)
                schema.Metadata![SchemaMetadata.RefExample] = exampleNode;
        }

        return Task.CompletedTask;
    }
}
