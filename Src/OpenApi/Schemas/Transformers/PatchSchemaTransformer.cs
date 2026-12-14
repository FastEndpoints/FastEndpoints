using System.Reflection;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

namespace FastEndpoints.OpenApi;

sealed class PatchSchemaTransformer(IOptionsMonitor<OpenApiOptions> options) : IOpenApiSchemaTransformer
{
    // GetOrCreateSchemaAsync runs this document's transformers again, including for recursive DTOs.
    readonly HashSet<Type> _resolving = [];

    public async Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken ct)
    {
        if (schema.Properties is not { Count: > 0 } properties)
            return;

        foreach (var prop in context.JsonTypeInfo.Properties)
        {
            // The runtime converter hides the wrapper's properties. Ask OpenAPI for the supplied value directly.
            if (SchemaMetadata.GetPatchValueType(prop.PropertyType) is not { } type || !properties.ContainsKey(prop.Name))
                continue;

            if (!prop.IsRequired)
                schema.Required?.Remove(prop.Name);

            // Only the built-in converter guarantees that the JSON shape matches T.
            if (prop.CustomConverter is not null || PatchTypeInfoResolver.HasCustomConverter(prop.PropertyType, Cfg.SerOpts.Options))
                continue;

            OpenApiSchema value;

            if (_resolving.Add(type))
            {
                try
                {
                    value = await context.GetOrCreateSchemaAsync(type, parameterDescription: null, ct);
                }
                finally
                {
                    _resolving.Remove(type);
                }
            }
            else
            {
                // ASP.NET resolves a repeated schema ID to the enclosing component. A direct reference
                // here would be expanded again during its schema walk.
                var typeInfo = context.JsonTypeInfo.Options.GetTypeInfo(type);
                var id = options.Get(context.DocumentName).CreateSchemaReferenceId(typeInfo);

                if (id is null)
                    continue;

                value = new() { Metadata = new Dictionary<string, object> { [SchemaMetadata.SchemaId] = id } };
            }

            // The value schema was generated without the declaring member. Keep its constraints local.
            if (value.Type?.HasFlag(JsonSchemaType.Array) is true && value.UniqueItems is not true)
            {
                OperationSchemaHelpers.ApplyUniqueItems(value, type, prop.AttributeProvider as MemberInfo);

                if (value.UniqueItems is true)
                    value.Metadata?.Remove(SchemaMetadata.SchemaId);
            }

            if (IsNullable(type, prop.AttributeProvider))
            {
                if (SchemaMetadata.HasSchemaId(value))
                    value = new() { OneOf = [new OpenApiSchema { Type = JsonSchemaType.Null }, value] };
                else
                    value.Type |= JsonSchemaType.Null;
            }

            properties[prop.Name] = value;
        }
    }

    static bool IsNullable(Type type, ICustomAttributeProvider? provider)
    {
        if (type.IsValueType)
            return Nullable.GetUnderlyingType(type) is not null;

        var info = provider switch
        {
            PropertyInfo property => new NullabilityInfoContext().Create(property),
            FieldInfo field => new NullabilityInfoContext().Create(field),
            _ => null
        };

        return info?.GenericTypeArguments is [{ WriteState: NullabilityState.Nullable }];
    }
}