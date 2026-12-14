using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FastEndpoints;
using FluentValidation;
using Shouldly;
using Xunit;

namespace Unit.FastEndpoints;

[Collection(RouteMapper.RouteMapperCollection.Name)]
public class PatchTests
{
    [Fact]
    public void omitted_fields_leave_existing_values_untouched()
    {
        Patch<string?> field = default;
        field.IsSet.ShouldBeFalse();
        field.IfSet(_ => throw new InvalidOperationException());
        field.OrElse("original").ShouldBe("original");
    }

    [Fact]
    public void explicit_null_clears_the_value()
    {
        Patch<string?> field = null;
        string? name = "original";
        field.IfSet(value => name = value);
        name.ShouldBeNull();
        field.IsSet.ShouldBeTrue();
        field.Value.ShouldBeNull();
        field.OrElse("original").ShouldBeNull();
    }

    [Theory]
    [InlineData(JsonIgnoreCondition.Never)]
    [InlineData(JsonIgnoreCondition.WhenWritingNull)]
    [InlineData(JsonIgnoreCondition.WhenWritingDefault)]
    public void json_preserves_null_and_supplied_defaults(JsonIgnoreCondition condition)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = condition }.ConfigurePatch();
        var request = new Request { Nickname = null, Count = 0, Active = false, Text = "" };

        var json = JsonSerializer.Serialize(request, options);
        json.ShouldBe("""{"nickname":null,"count":0,"active":false,"text":""}""");

        var result = JsonSerializer.Deserialize<Request>(json, options)!;
        result.DisplayName.IsSet.ShouldBeFalse();
        result.Nickname.OrElse("original").ShouldBeNull();
        result.Count.OrElse(42).ShouldBe(0);
        result.Active.OrElse(true).ShouldBeFalse();
        result.Text.OrElse("original").ShouldBe("");
        Should.Throw<JsonException>(() => JsonSerializer.Deserialize<Request>("""{"active":null}""", options));
    }

    [Fact]
    public void supplied_fields_still_respect_the_callers_serialization_predicate()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(Request))
                info.Properties.Single(p => p.Name == nameof(Request.Nickname)).ShouldSerialize = (_, _) => false;
        });
        var options = new JsonSerializerOptions { TypeInfoResolver = resolver }.ConfigurePatch();

        JsonSerializer.Serialize(new Request { Nickname = "private", Active = false }, options).ShouldBe("""{"Active":false}""");
    }

    [Fact]
    public void patch_support_preserves_generated_writers_for_ordinary_responses()
    {
        var options = new JsonSerializerOptions(PatchTestContext.Default.Options).ConfigurePatch();

        // Serialization-only generation has no metadata fallback if a global converter disables the writer.
        JsonSerializer.Serialize(new Response(42), options).ShouldBe("""{"id":42}""");

        var values = JsonSerializer.Deserialize<Patch<int>[]>("[0,1]", options)!;
        values[0].IsSet.ShouldBeTrue();
        JsonSerializer.Serialize(values, options).ShouldBe("[0,1]");
    }

    [Fact]
    public void endpoint_contexts_resolve_newest_first_between_patch_and_framework_resolvers()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.ConfigureSerializer(new Config(), null);
        var chain = options.TypeInfoResolverChain;

        options.AddEndpointContext(new PatchTestContext());
        var first = chain[1];
        options.AddEndpointContext(new PatchTestContext());

        chain[0].ShouldBeSameAs(PatchTypeInfoResolver.Instance);
        chain[1].ShouldNotBeSameAs(first);
        chain[2].ShouldBeSameAs(first);
        chain[3].ShouldBeOfType<FastEndpointsSerializerContext>();
    }

    [Fact]
    public void user_converter_takes_precedence_over_the_patch_resolver()
    {
        var options = new JsonSerializerOptions(PatchTestContext.Default.Options) { Converters = { new CustomConverter() } }.ConfigurePatch();

        JsonSerializer.Deserialize<Patch<int>>("1", options).Value.ShouldBe(2);
        JsonSerializer.Serialize(new Patch<int>(2), options).ShouldBe("1");
    }

    [Fact]
    public async Task validation_skips_omitted_fields_and_reports_the_original_property()
    {
        var options = ValidatorOptions.Global;
        var propertyNameResolver = options.PropertyNameResolver;
        var displayNameResolver = options.DisplayNameResolver;

        try
        {
            options.PropertyNameResolver = (_, member, _) => member?.Name;
            options.DisplayNameResolver = (_, member, _) => member?.Name == nameof(Request.Nickname) ? "Public nickname" : null;

            var validator = new RequestValidator();
            (await validator.ValidateAsync(new Request())).IsValid.ShouldBeTrue();
            var result = await validator.ValidateAsync(new Request { DisplayName = "", Nickname = null, Count = 0 });

            result.Errors.Select(e => e.PropertyName).ShouldBe(["DisplayName", "Nickname", "Count"]);
            result.Errors[0].ErrorMessage.ShouldContain("Display Name");
            result.Errors[1].ErrorMessage.ShouldContain("Public nickname");
            (await validator.ValidateAsync(new Request { DisplayName = "Jane", Count = 1 })).IsValid.ShouldBeTrue();

            var nested = new ParentValidator();
            (await nested.ValidateAsync(new Parent())).IsValid.ShouldBeTrue();
            (await nested.ValidateAsync(new Parent(new()))).IsValid.ShouldBeTrue();
            (await nested.ValidateAsync(new Parent(new() { DisplayName = "" }))).IsValid.ShouldBeFalse();
        }
        finally
        {
            options.PropertyNameResolver = propertyNameResolver;
            options.DisplayNameResolver = displayNameResolver;
        }
    }

    record Parent(Request? Child = null);

    class ParentValidator : Validator<Parent>
    {
        public ParentValidator()
        {
            RuleForPatch(x => x.Child!.DisplayName).NotEmpty().When(x => x.Child is not null);
        }
    }

    [Fact]
    public void patch_fields_reject_conflicting_binding_attributes()
    {
        AssertRejected<ClaimRequest>();
        AssertRejected<PermissionRequest>();
        AssertRejected<BodyRequest>();

        static void AssertRejected<TRequest>() where TRequest : notnull
        {
            var error = Should.Throw<TypeInitializationException>(() => new RequestBinder<TRequest>());
            error.InnerException.ShouldBeOfType<InvalidOperationException>().Message.ShouldContain(typeof(TRequest).Name);
        }
    }

    [Fact]
    public void test_url_uses_the_route_value_even_when_a_patch_field_has_the_same_name()
    {
        IEndpoint.SetTestUrl(typeof(RenameEndpoint), "articles/{slug}");
        using var client = new HttpClient();
        var request = new RenameRequest { CurrentSlug = "original", Slug = "new" };

        client.GetTestUrlFor<RenameEndpoint>(request).ShouldBe("articles/original");
    }

    class RenameEndpoint : Endpoint<RenameRequest>;

    class RenameRequest
    {
        [BindFrom("slug")]
        public string CurrentSlug { get; set; } = "";
        public Patch<string> Slug { get; set; }
    }

    class ClaimRequest
    {
        [FromClaim]
        public Patch<string> Tenant { get; set; }
    }

    class PermissionRequest
    {
        [HasPermission("Admin")]
        public Patch<bool> IsAdmin { get; set; }
    }

    class BodyRequest
    {
        [FromBody]
        public Patch<string> Name { get; set; }
    }

    class Request
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public Patch<string> DisplayName { get; set; }
        public Patch<string?> Nickname { get; set; }
        public Patch<int?> Count { get; set; }
        public Patch<bool> Active { get; set; }
        public Patch<string> Text { get; set; }
    }

    internal record Response(int Id);

    sealed class CustomConverter : JsonConverter<Patch<int>>
    {
        public override Patch<int> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetInt32() + 1;

        public override void Write(Utf8JsonWriter writer, Patch<int> value, JsonSerializerOptions options)
            => writer.WriteNumberValue(value.Value - 1);
    }

    class RequestValidator : Validator<Request>
    {
        public RequestValidator()
        {
            RuleForPatch(x => x.DisplayName).NotEmpty().MaximumLength(10);
            RuleForPatch(x => x.Nickname).NotNull();
            RuleForPatch(x => x.Count).GreaterThan(0);
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(PatchTests.Response), GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(Patch<int>[]))]
partial class PatchTestContext : JsonSerializerContext;