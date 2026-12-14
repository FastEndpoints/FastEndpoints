using FastEndpoints;
using FastEndpoints.OpenApi;

namespace OpenApi;

[Collection(PolymorphicOneOfCollection.Name)]
public class RequestDescriptionOverrideTests
{
    [Fact]
    public async Task endpoint_overrides_take_precedence_over_reference_local_xml_summaries()
    {
        using var hostScope = new RequestHostScope();
        await using var app = RequestHost.Build(
            type => type == typeof(TypeSummaryEndpoint) ||
                    type == typeof(CustomSummaryEndpoint) ||
                    type == typeof(PropertySummaryEndpoint) ||
                    type == typeof(UnchangedEndpoint) ||
                    type == typeof(ResponseSummaryEndpoint),
            o => o.ShortSchemaNames = true);
        using var client = await RequestHost.StartAsync(app);

        await foreach (var document in RequestHost.FetchDocumentTwiceAsync(client))
        {
            JsonNode Body(string route)
                => document["paths"]![route]!["post"]!["requestBody"]!["content"]!["application/json"]!["schema"]!;

            foreach (var (route, description) in new[]
                     {
                         ("/description/type", "type summary"),
                         ("/description/custom", "endpoint summary"),
                         ("/description/property", "property summary"),
                         ("/description/unchanged", "property summary")
                     })
            {
                var properties = document.ResolveSchema(Body(route))["properties"]!;
                (properties["child"]!["description"] ?? document.ResolveSchema(properties["child"]!)["description"])!
                    .GetValue<string>().ShouldBe(description);
                properties["other"]!["$ref"]!.GetValue<string>().ShouldBe($"#/components/schemas/{SchemaNameGenerator.GetReferenceId(typeof(Child), true)}");
                properties["other"]!["description"]!.GetValue<string>().ShouldBe("other property summary");
            }

            Body("/description/property")["$ref"]!.GetValue<string>()
                .ShouldBe(Body("/description/unchanged")["$ref"]!.GetValue<string>());
            var requestProperties = document.ResolveSchema(Body("/description/unchanged"))["properties"]!;
            requestProperties["child"]!["description"]!.GetValue<string>().ShouldBe("property summary");
            var childReference = requestProperties["child"]!["$ref"]!.GetValue<string>();
            document.ResolveSchema(Body("/description/type"))["properties"]!["child"]!["$ref"]!.GetValue<string>().ShouldBe(childReference);
            Body("/description/type")["$ref"]!.GetValue<string>()
                .ShouldNotBe(Body("/description/unchanged")["$ref"]!.GetValue<string>());
            document.ResolveSchema(requestProperties["child"]!)["description"]!.GetValue<string>().ShouldBe("type summary");

            var response = document["paths"]!["/description/response"]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!;
            var responseChild = document.ResolveSchema(response)["properties"]!["child"]!;
            (responseChild["description"] ?? document.ResolveSchema(responseChild)["description"])!.GetValue<string>().ShouldBe("endpoint summary");
        }
    }

    /// <summary>type summary</summary>
    public sealed class Child
    {
        public string Name { get; set; } = "";
    }

    public sealed class Request
    {
        /// <summary>property summary</summary>
        public Child Child { get; set; } = new();

        /// <summary>other property summary</summary>
        public Child Other { get; set; } = new();
    }

    public sealed class Response
    {
        /// <summary>property summary</summary>
        public Child Child { get; set; } = new();
    }

    public sealed class ResponseSummaryEndpoint : EndpointWithoutRequest<Response>
    {
        public override void Configure()
        {
            Get("/description/response");
            AllowAnonymous();
            Summary(s => s.ResponseParam<Response>(r => r.Child, "endpoint summary"));
        }

        public override Task HandleAsync(CancellationToken ct) => Send.OkAsync(new(), ct);
    }

    public sealed class TypeSummaryEndpoint : Endpoint<Request>
    {
        public override void Configure()
        {
            Post("/description/type");
            AllowAnonymous();
            Summary(s => s.Params["child"] = "type summary");
        }

        public override Task HandleAsync(Request req, CancellationToken ct) => Task.CompletedTask;
    }

    public sealed class CustomSummaryEndpoint : Endpoint<Request>
    {
        public override void Configure()
        {
            Post("/description/custom");
            AllowAnonymous();
            Summary(s => s.Params["child"] = "endpoint summary");
        }

        public override Task HandleAsync(Request req, CancellationToken ct) => Task.CompletedTask;
    }

    public sealed class PropertySummaryEndpoint : Endpoint<Request>
    {
        public override void Configure()
        {
            Post("/description/property");
            AllowAnonymous();
            Summary(s => s.Params["child"] = "property summary");
        }

        public override Task HandleAsync(Request req, CancellationToken ct) => Task.CompletedTask;
    }

    public sealed class UnchangedEndpoint : Endpoint<Request>
    {
        public override void Configure()
        {
            Post("/description/unchanged");
            AllowAnonymous();
        }

        public override Task HandleAsync(Request req, CancellationToken ct) => Task.CompletedTask;
    }
}
