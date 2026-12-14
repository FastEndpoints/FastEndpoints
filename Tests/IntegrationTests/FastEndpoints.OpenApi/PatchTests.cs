using System.ComponentModel;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FastEndpoints;
using FastEndpoints.OpenApi;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace OpenApi;

[Collection(PolymorphicOneOfCollection.Name)]
public class PatchTests
{
    [Fact]
    public void test_services_preserve_patch_fields_with_custom_http_json_options()
    {
        using var scope = new HostGlobalStateScope();
        var context = new DefaultHttpContext();
        context.AddTestServices(services => services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = null));
        using var provider = (ServiceProvider)context.RequestServices;

        JsonSerializer.Serialize(new Change { Count = 0 }, Config.SerOpts.Options).ShouldBe("""{"Count":0}""");
    }

    [Fact]
    public async Task patch_request_matches_the_json_contract()
    {
        using var hostScope = new RequestHostScope();
        MainExtensions.SerializerConfigured = false;
        await using var app = RequestHost.Build(
            type => type == typeof(UpdateEndpoint) ||
                    type == typeof(ContextEndpoint) ||
                    type == typeof(ContextEchoEndpoint) ||
                    type == typeof(RequiredEndpoint) ||
                    type == typeof(UpdateValidator));
        using var client = await RequestHost.StartAsync(app);

        var (response, user) = await client.PATCHAsync<UpdateEndpoint, Request, User>(new() { Id = 42, Nickname = null });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        user.ShouldBe(new User(42, "Jane", null));

        using var raw = await client.PatchAsync("/users/23?nickname=null", Json("""{"displayName":"Sam","code":"42"}"""));
        raw.StatusCode.ShouldBe(HttpStatusCode.OK);
        var updated = JsonNode.Parse(await raw.Content.ReadAsStringAsync())!;
        updated["id"]!.GetValue<int>().ShouldBe(23);
        updated["displayName"]!.GetValue<string>().ShouldBe("Sam");
        updated["nickname"]!.GetValue<string>().ShouldBe("JJ");

        foreach (var invalid in new[] { """{"displayName":null}""", """{"displayName":""}""" })
            await AssertPatchErrorAsync(invalid, "displayName");

        var (contextResponse, fromContext) = await client.PATCHAsync<ContextEndpoint, Request, User>(new() { Id = 42, Nickname = null });
        contextResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        fromContext.ShouldBe(user);

        const string changes = """{"nickname":null,"count":0}""";
        using var echo = await client.PatchAsync("/context-echo", Json(changes));
        echo.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await echo.Content.ReadAsStringAsync()).ShouldBe(changes);

        foreach (var (json, key) in new[]
                 {
                     ("""{"enabled":null}""", "enabled"),
                     ("""{"code":42}""", "code"),
                     ("""{"root":{"child":{"parent":42}}}""", "root.child.parent"),
                     ("""{"address":{"city":42}}""", "address.city"),
                     ("""{"addresses":[{"city":"London"},{"city":42}]}""", "addresses[1].city")
                 })
            await AssertPatchErrorAsync(json, key);

        foreach (var incomplete in new[] { """{"active":false}""", """{"name":null}""" })
        {
            using var missing = await client.PatchAsync("/required/original", Json(incomplete));
            missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        using var complete = await client.PatchAsync("/required/original", Json("""{"active":false,"name":null}"""));
        complete.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var document = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json"))!;
        document.ToJsonString().ShouldNotContain("isSet");
        // The route token identifies the current name. Only JSON supplies the replacement.
        var requiredSchema = document.ResolveJsonRequestSchema("/required/{name}", "patch");
        requiredSchema["properties"]!["name"].ShouldNotBeNull();
        requiredSchema["required"].ShouldNotBeNull().AsArray().Select(n => n!.GetValue<string>()).ShouldBe(["active", "name"], ignoreOrder: true);
        var parameter = document["paths"]!["/required/{name}"]!["patch"]!["parameters"]!.AsArray().Single()!;
        parameter["in"]!.GetValue<string>().ShouldBe("path");
        parameter["name"]!.GetValue<string>().ShouldBe("name");

        var schema = document.ResolveJsonRequestSchema("/users/{id}", "patch");
        schema["required"]?.AsArray().ShouldBeEmpty();
        var props = schema["properties"]!;
        props["displayName"]!["type"]!.GetValue<string>().ShouldBe("string");
        AssertNullable(props["nickname"]!, "string");
        AssertNullable(props["age"]!, "integer");
        props["code"].ShouldNotBeNull()["type"].ShouldBeNull();
        props["enabled"]!["type"]!.GetValue<string>().ShouldBe("boolean");
        var addressSchema = document.ResolveSchema(props["address"]!);
        addressSchema["properties"]!["city"].ShouldNotBeNull();
        addressSchema["type"]!.GetValue<string>().ShouldBe("object");
        props["displayName"]!["description"]!.GetValue<string>().ShouldBe("The public name.");
        props["displayName"]!["examples"]![0]!.GetValue<string>().ShouldBe("Sam");
        props["address"]!["description"]!.GetValue<string>().ShouldBe("Postal address.");
        addressSchema["description"]!.GetValue<string>().ShouldBe("A delivery destination.");
        AssertNullableReference(props["office"]!, props["address"]!);
        var tags = document.ResolveSchema(props["tags"]!);
        tags["uniqueItems"].ShouldBeNull();
        AssertNullable(tags, "array");
        tags["description"].ShouldNotBeNull().GetValue<string>().ShouldBe("Send null to clear tags.");
        tags["examples"].ShouldNotBeNull()[0]![0]!.GetValue<string>().ShouldBe("news");
        props["nickname"]!["description"]!.GetValue<string>().ShouldBe("Name shown to friends.");
        AssertNullable(props["alias"]!, "string");

        var keys = document.ResolveSchema(props["keys"]!);
        AssertNullable(keys, "array");
        keys["uniqueItems"].ShouldNotBeNull().GetValue<bool>().ShouldBeTrue();
        document.ResolveSchema(props["labels"]!)["uniqueItems"].ShouldBeNull();

        var root = props["root"]!;
        root["description"]!.GetValue<string>().ShouldBe("Root of the tree.");
        var node = document.ResolveSchema(root);
        node["description"].ShouldBeNull();
        var children = node["properties"]!;
        AssertNullableReference(children["child"]!, root);
        children["parent"]!["$ref"]!.GetValue<string>().ShouldBe(root["$ref"]!.GetValue<string>());
        children["parent"]!["description"]!.GetValue<string>().ShouldBe("Parent node.");

        async Task AssertPatchErrorAsync(string json, string expectedKey)
        {
            using var error = await client.PatchAsync("/users/23", Json(json));
            error.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            var errors = JsonNode.Parse(await error.Content.ReadAsStringAsync())!["errors"]!.AsObject();
            errors.Single().Key.ShouldBe(expectedKey);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task patch_responses_round_trip_with_ordinary_and_typed_results(bool openApi, bool generated)
    {
        using var hostScope = new RequestHostScope();
        MainExtensions.SerializerConfigured = false;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddFastEndpoints([typeof(EchoEndpoint), typeof(TypedEchoEndpoint)]);

        if (generated)
            builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, PatchContext.Default));

        if (openApi)
            builder.Services.OpenApiDocument();

        await using var app = builder.Build();
        app.UseFastEndpoints();

        if (openApi)
            app.MapOpenApi();

        await app.StartAsync();
        using var client = app.GetTestClient();

        var document = openApi ? JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json")) : null;
        await AssertEchoAsync<EchoEndpoint>("/echo");
        await AssertEchoAsync<TypedEchoEndpoint>("/typed");

        async Task AssertEchoAsync<TEndpoint>(string route) where TEndpoint : IEndpoint
        {
            foreach (var (request, json) in new[]
                     {
                         (new Change(), "{}"),
                         (new Change { Nickname = null, Count = 0 }, """{"nickname":null,"count":0}"""),
                         (new Change { Address = new Address("Kandy") }, """{"address":{"city":"Kandy"}}""")
                     })
            {
                var (response, dto) = await client.PATCHAsync<TEndpoint, Change, Change>(request);
                response.StatusCode.ShouldBe(HttpStatusCode.OK);
                (await response.Content.ReadAsStringAsync()).ShouldBe(json);
                dto.ShouldNotBeNull();
                dto.Nickname.ShouldBe(request.Nickname);
                dto.Count.ShouldBe(request.Count);
                dto.Address.ShouldBe(request.Address);
            }

            if (document is null)
                return;

            var responseSchema = document["paths"]![route]!["patch"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!;
            var schema = document.ResolveSchema(responseSchema);
            schema["required"]?.AsArray().ShouldBeEmpty();
            var props = schema["properties"]!;
            AssertNullable(props["nickname"]!, "string");
            props["count"]!["type"]!.GetValue<string>().ShouldBe("integer");
            var address = document.ResolveSchema(props["address"]!);
            address["properties"]!["city"]!["type"]!.GetValue<string>().ShouldBe("string");
        }
    }

    static StringContent Json(string json)
        => new(json, Encoding.UTF8, "application/json");

    static void AssertNullable(JsonNode schema, string type)
        => schema["type"]!.AsArray().Select(t => t!.GetValue<string>()).ShouldBe([type, "null"], ignoreOrder: true);

    static void AssertNullableReference(JsonNode schema, JsonNode target)
    {
        var options = schema["oneOf"]!.AsArray();
        options.Single(o => o!["type"] is not null)!["type"]!.GetValue<string>().ShouldBe("null");
        options.Single(o => o!["$ref"] is not null)!["$ref"]!.GetValue<string>().ShouldBe(target["$ref"]!.GetValue<string>());
    }

    public class Request
    {
        public int Id { get; set; }

        /// <summary>The public name.</summary>
        /// <example>Sam</example>
        public Patch<string> DisplayName { get; set; }

        [Description("Name shown to friends.")]
        public Patch<string?> Nickname { get; set; }
        public Patch<int?> Age { get; set; }

        [JsonConverter(typeof(CodeConverter))]
        public Patch<int> Code { get; set; }

        [JsonPropertyName("enabled")]
        public Patch<bool> Active { get; set; }

        /// <summary>Postal address.</summary>
        public Patch<Address> Address { get; set; }
        public Patch<List<Address>> Addresses { get; set; }
        public Patch<Address?> Office { get; set; }

        /// <example>["news"]</example>
        [Description("Send null to clear tags.")]
        public Patch<List<string>?> Tags { get; set; }
        public Patch<List<string>> Labels { get; set; }

        [UniqueItems]
        public Patch<List<string>?> Keys { get; set; }

        [JsonInclude]
        public Patch<string?> Alias;

        [Description("Root of the tree.")]
        public Patch<Node> Root { get; set; }
    }

    public class CodeConverter : JsonConverter<Patch<int>>
    {
        public override Patch<int> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => int.TryParse(reader.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var code) ? code : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, Patch<int> value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public class Node
    {
        public Patch<Node?> Child { get; set; }

        [Description("Parent node.")]
        public Patch<Node> Parent { get; set; }
    }

    /// <summary>A delivery destination.</summary>
    public record Address(string City);
    public record User(int Id, string DisplayName, string? Nickname);

    public class UpdateValidator : Validator<Request>
    {
        public UpdateValidator()
        {
            RuleForPatch(x => x.DisplayName).NotEmpty();
        }
    }

    public class UpdateEndpoint : Endpoint<Request, User>
    {
        public override void Configure()
        {
            Patch("/users/{Id:int}");
            AllowAnonymous();
        }

        public override Task HandleAsync(Request req, CancellationToken ct)
            => Send.OkAsync(new(req.Id, req.DisplayName.OrElse("Jane"), req.Nickname.OrElse("JJ")), ct);
    }

    public class ContextEndpoint : UpdateEndpoint
    {
        public override void Configure()
        {
            Patch("/context/{Id:int}");
            AllowAnonymous();
            SerializerContext(PatchContext.Default);
        }
    }

    public class RequiredRequest
    {
        public required Patch<bool> Active { get; set; }

        [JsonRequired]
        public Patch<string?> Name { get; set; }
    }

    public class RequiredEndpoint : Endpoint<RequiredRequest>
    {
        public override void Configure()
        {
            Patch("/required/{name}");
            AllowAnonymous();
        }

        public override Task HandleAsync(RequiredRequest req, CancellationToken ct)
            => Send.NoContentAsync(ct);
    }

    public class Change
    {
        public Patch<string?> Nickname { get; set; }
        public Patch<int> Count { get; set; }
        public Patch<Address> Address { get; set; }
    }

    public class EchoEndpoint : Endpoint<Change, Change>
    {
        public override void Configure()
        {
            Patch("/echo");
            AllowAnonymous();
        }

        public override Task HandleAsync(Change req, CancellationToken ct)
            => Send.OkAsync(req, ct);
    }

    public class ContextEchoEndpoint : EchoEndpoint
    {
        public override void Configure()
        {
            Patch("/context-echo");
            AllowAnonymous();
            SerializerContext(PatchContext.Default);
        }
    }

    public class TypedEchoEndpoint : Endpoint<Change, Ok<Change>>
    {
        public override void Configure()
        {
            Patch("/typed");
            AllowAnonymous();
        }

        public override Task<Ok<Change>> ExecuteAsync(Change req, CancellationToken ct)
            => Task.FromResult(TypedResults.Ok(req));
    }
}

[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(PatchTests.Request))]
[JsonSerializable(typeof(PatchTests.Change))]
[JsonSerializable(typeof(PatchTests.User))]
[JsonSerializable(typeof(ErrorResponse))]
partial class PatchContext : JsonSerializerContext;