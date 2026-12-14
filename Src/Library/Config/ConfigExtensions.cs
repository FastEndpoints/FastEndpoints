using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http.Json;

namespace FastEndpoints;

static class ConfigExtensions
{
    internal static void ConfigureSerializer(this JsonSerializerOptions opts, Cfg cfg, Action<Cfg>? configAction)
    {
        // Reinsert the HTTP patch resolver ahead of any contexts added by configAction.
        opts.TypeInfoResolverChain.Remove(PatchTypeInfoResolver.Instance);
        opts.TypeInfoResolver = opts.TypeInfoResolver?.WithAddedModifier(
            ti =>
            {
                if (ti.Kind != JsonTypeInfoKind.Object)
                    return;

                for (var i = 0; i < ti.Properties.Count; i++)
                {
                    var pi = ti.Properties[i];

                    //make non-json binding source props not required
                    if (pi.AttributeProvider?.IsDefined(Types.NonJsonBindingAttribute, true) is true)
                        pi.IsRequired = false;

                    //ignore dto props marked with [ToHeader]
                    if (pi.AttributeProvider?.IsDefined(Types.ToHeaderAttribute, true) is true)
                        pi.ShouldSerialize = (_, _) => false;

                    //ignore dto props marks with [FromHeader] and the property type ends with 'HeaderValue'. see: AddTypedHeaderValueParsers
                    if (pi.AttributeProvider?.IsDefined(Types.FromHeaderAttribute, true) is true && pi.PropertyType.Name.EndsWith("HeaderValue"))
                        ti.Properties.RemoveAt(i);
                }
            });
        configAction?.Invoke(cfg);
        opts.ConfigurePatch();
        opts.InsertContext(new FastEndpointsSerializerContext(new(opts)));
    }

    internal static void AddEndpointContext(this JsonSerializerOptions opts, JsonSerializerContext context)
        => opts.InsertContext(context.WithAddedModifier(ConfigurePatchProperties));

    static void InsertContext(this JsonSerializerOptions opts, IJsonTypeInfoResolver context)
    {
        // Resolve Patch<T> before a generated context can treat it as an ordinary object.
        var chain = opts.TypeInfoResolverChain;
        chain.Insert(chain is [PatchTypeInfoResolver, ..] ? 1 : 0, context);
    }

    internal static JsonSerializerOptions ConfigurePatch(this JsonSerializerOptions opts)
    {
        if (opts.TypeInfoResolverChain.Contains(PatchTypeInfoResolver.Instance))
            return opts;

        opts.TypeInfoResolver ??= new JsonOptions().SerializerOptions.TypeInfoResolver;
        opts.TypeInfoResolver = opts.TypeInfoResolver?.WithAddedModifier(ConfigurePatchProperties);
        opts.TypeInfoResolverChain.Insert(0, PatchTypeInfoResolver.Instance);

        return opts;
    }

    static void ConfigurePatchProperties(JsonTypeInfo typeInfo)
    {
        foreach (var prop in typeInfo.Properties)
        {
            // HTTP and FastEndpoints options can share the underlying resolver.
            if (prop.PropertyType.IsPatch() && prop.ShouldSerialize?.Target is not PatchPredicate)
                prop.ShouldSerialize = new PatchPredicate(prop.ShouldSerialize).ShouldSerialize;
        }
    }

    sealed class PatchPredicate(Func<object, object?, bool>? predicate)
    {
        internal bool ShouldSerialize(object obj, object? value)
            => value is IPatch { IsSet: true } && (predicate is null || predicate(obj, value));
    }
}