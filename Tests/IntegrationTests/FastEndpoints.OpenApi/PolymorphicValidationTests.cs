using System.Text.Json.Serialization;
using FastEndpoints;
using FastEndpoints.OpenApi;
using FluentValidation;
using Microsoft.OpenApi;

namespace OpenApi;

[Collection(PolymorphicOneOfCollection.Name)]
public class PolymorphicValidationTests
{
    [Fact]
    public void cloned_discriminator_mapping_is_independent_and_preserves_references()
    {
        var reference = new OpenApiSchemaReference("Derived");
        IOpenApiSchema source = new OpenApiSchema
        {
            Discriminator = new OpenApiDiscriminator
            {
                PropertyName = "type",
                Mapping = new Dictionary<string, OpenApiSchemaReference>
                {
                    ["simple"] = reference,
                    ["Simple"] = reference
                }
            }
        };

        var clone = source.CloneAsConcreteSchema()!;
        var original = source.Discriminator!;
        clone.Discriminator.ShouldNotBeNull();
        clone.Discriminator.ShouldNotBeSameAs(original);
        clone.Discriminator.PropertyName.ShouldBe("type");
        clone.Discriminator.Mapping.ShouldNotBeSameAs(original.Mapping);
        clone.Discriminator.Mapping!["simple"].ShouldBeSameAs(reference);
        clone.Discriminator.Mapping["Simple"].ShouldBeSameAs(reference);

        clone.Discriminator.Mapping.Remove("simple");
        clone.Discriminator.Mapping["other"] = new OpenApiSchemaReference("Other");
        original.Mapping!.Keys.Order().ShouldBe(new[] { "Simple", "simple" }.Order());
        original.Mapping["simple"].ShouldBeSameAs(reference);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task polymorphic_child_validators_preserve_mappings_and_isolate_constraints(bool useOneOf)
    {
        using var hostScope = new RequestHostScope();
        await using var app = RequestHost.Build(
            type => type == typeof(ValidatedEndpoint) ||
                    type == typeof(EmptyValidatorEndpoint) ||
                    type == typeof(PlainEndpoint),
            o =>
            {
                o.UseOneOfForPolymorphism = useOneOf;
                o.ConfigureOpenApi = options => options.AddSchemaTransformer((schema, context, _) =>
                {
                    if (context.JsonTypeInfo.Type == typeof(Base) && schema.Discriminator?.Mapping is { } mapping)
                        mapping["Simple"] = mapping["simple"];

                    return Task.CompletedTask;
                });
            });
        using var client = await RequestHost.StartAsync(app);

        await foreach (var document in RequestHost.FetchDocumentTwiceAsync(client))
        {
            foreach (var path in new[] { "/polymorphic-validated", "/polymorphic-empty-validator", "/polymorphic-plain" })
            {
                var body = document["paths"]![path]!["post"]!["requestBody"]!["content"]!["application/json"]!["schema"]!;
                var properties = document.ResolveSchema(body)["properties"]!;
                var field = document.ResolveSchema(properties["field"]!);
                field["discriminator"]!["propertyName"]!.GetValue<string>().ShouldBe("type");
                var mappings = field["discriminator"]!["mapping"]!.AsObject();
                mappings.Count.ShouldBe(3);
                mappings["Simple"]!.GetValue<string>().ShouldBe(mappings["simple"]!.GetValue<string>());
                var mapping = mappings["simple"]!.GetValue<string>();
                var derived = document.ResolveSchema(new JsonObject { ["$ref"] = mapping });
                derived["properties"]!["name"].ShouldNotBeNull();
                var alternatives = field[useOneOf ? "oneOf" : "anyOf"]!.AsArray();
                // The existing oneOf conversion emits one branch per mapping key, including aliases.
                alternatives.Count.ShouldBe(useOneOf ? 3 : 2);
                field[useOneOf ? "anyOf" : "oneOf"].ShouldBeNull();
                var expectedReferences = new[] { mapping, mappings["other"]!.GetValue<string>(), mapping };
                alternatives.Select(branch => branch!["$ref"]!.GetValue<string>()).Order()
                            .ShouldBe((useOneOf ? expectedReferences : expectedReferences.Take(2)).Order());

                foreach (var alternative in alternatives)
                {
                    var localDerived = document.ResolveSchema(alternative!);
                    var minLength = document.ResolveSchema(localDerived["properties"]!["label"]!)["minLength"];

                    if (path == "/polymorphic-validated")
                        minLength!.GetValue<int>().ShouldBe(3);
                    else
                        minLength.ShouldBeNull();
                }
            }
        }
    }

    [Theory]
    [InlineData("allOf")]
    [InlineData("oneOf")]
    [InlineData("anyOf")]
    public void repeated_composite_ids_retarget_aliases_only_on_the_first_replacement(string compositeKind)
    {
        var component = new OpenApiSchema { Type = JsonSchemaType.Object };
        var document = new OpenApiDocument
        {
            Components = new OpenApiComponents
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["Derived"] = component,
                    ["Other"] = new OpenApiSchema { Type = JsonSchemaType.Object }
                }
            }
        };
        document.RegisterComponents();
        var reference = new OpenApiSchemaReference("Derived", document) { Description = "Original branch" };
        var aliasReference = new OpenApiSchemaReference("Derived", document) { Description = "Alias branch" };
        var otherReference = new OpenApiSchemaReference("Other", document);
        IList<IOpenApiSchema> branches = [reference, reference, otherReference];
        var schema = new OpenApiSchema
        {
            Discriminator = new OpenApiDiscriminator
            {
                PropertyName = "type",
                Mapping = new Dictionary<string, OpenApiSchemaReference>
                {
                    ["simple"] = reference,
                    ["Simple"] = aliasReference,
                    ["other"] = otherReference,
                    ["unmatched"] = new("Unmatched")
                }
            },
            AllOf = compositeKind == "allOf" ? branches : null,
            OneOf = compositeKind == "oneOf" ? branches : null,
            AnyOf = compositeKind == "anyOf" ? branches : null
        };
        var sharedContext = new SharedContext();
        var resolver = FakeItEasy.A.Fake<IServiceResolver>();
        using var applier = new ValidationSchemaApplier(
            sharedContext, sharedContext.For(document), resolver, null, resolver.CreateScope,
            ValidationRuleCatalog.DefaultRules, true, "POST:/test", "requestBody", true);
        var rules = new CachedValidatorRules(new(new Dictionary<string, List<IValidationRule>>()), []);

        applier.ApplyValidatorRules(schema, rules, string.Empty, []);

        var firstId = ((OpenApiSchemaReference)branches[0]).GetReferenceId();
        var secondId = ((OpenApiSchemaReference)branches[1]).GetReferenceId();
        firstId.ShouldNotBe("Derived");
        secondId.ShouldNotBe("Derived");
        secondId.ShouldNotBe(firstId);
        var mapping = schema.Discriminator.Mapping!;
        mapping["simple"].GetReferenceId().ShouldBe(firstId);
        mapping["Simple"].GetReferenceId().ShouldBe(firstId);
        mapping["other"].GetReferenceId().ShouldBe(((OpenApiSchemaReference)branches[2]).GetReferenceId());
        mapping["other"].GetReferenceId().ShouldNotBe("Other");
        mapping["unmatched"].GetReferenceId().ShouldBe("Unmatched");
        mapping["simple"].ShouldNotBeSameAs(reference);
        mapping["Simple"].ShouldNotBeSameAs(aliasReference);
        mapping["simple"].Description.ShouldBe("Original branch");
        mapping["Simple"].Description.ShouldBe("Alias branch");
        reference.GetReferenceId().ShouldBe("Derived");
        otherReference.GetReferenceId().ShouldBe("Other");
    }

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
    [JsonDerivedType(typeof(Derived), "simple")]
    [JsonDerivedType(typeof(OtherDerived), "other")]
    public abstract class Base
    {
        public string Label { get; set; } = "";
    }

    public sealed class Derived : Base
    {
        public required string Name { get; init; }
    }

    public sealed class OtherDerived : Base
    {
        public int Count { get; init; }
    }

    public sealed class ValidatedRequest
    {
        public Base Field { get; set; } = null!;
    }

    public sealed class EmptyValidatorRequest
    {
        public Base Field { get; set; } = null!;
    }

    public sealed class PlainRequest
    {
        public Base Field { get; set; } = null!;
    }

    public sealed class BaseValidator : AbstractValidator<Base>
    {
        public BaseValidator() => RuleFor(x => x.Label).MinimumLength(3);
    }

    public sealed class EmptyBaseValidator : AbstractValidator<Base>;

    public sealed class RequestValidator : Validator<ValidatedRequest>
    {
        public RequestValidator() => RuleFor(x => x.Field).SetValidator(new BaseValidator());
    }

    public sealed class EmptyRequestValidator : Validator<EmptyValidatorRequest>
    {
        public EmptyRequestValidator() => RuleFor(x => x.Field).SetValidator(new EmptyBaseValidator());
    }

    public sealed class ValidatedEndpoint : Endpoint<ValidatedRequest>
    {
        public override void Configure()
        {
            Post("/polymorphic-validated");
            AllowAnonymous();
            Validator<RequestValidator>();
        }

        public override Task HandleAsync(ValidatedRequest req, CancellationToken ct) => Send.NoContentAsync(ct);
    }

    public sealed class EmptyValidatorEndpoint : Endpoint<EmptyValidatorRequest>
    {
        public override void Configure()
        {
            Post("/polymorphic-empty-validator");
            AllowAnonymous();
            Validator<EmptyRequestValidator>();
        }

        public override Task HandleAsync(EmptyValidatorRequest req, CancellationToken ct) => Send.NoContentAsync(ct);
    }

    public sealed class PlainEndpoint : Endpoint<PlainRequest>
    {
        public override void Configure()
        {
            Post("/polymorphic-plain");
            AllowAnonymous();
        }

        public override Task HandleAsync(PlainRequest req, CancellationToken ct) => Send.NoContentAsync(ct);
    }
}
