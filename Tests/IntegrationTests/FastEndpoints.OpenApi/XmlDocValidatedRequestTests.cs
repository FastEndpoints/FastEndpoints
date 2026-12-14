using FastEndpoints;
using FluentValidation;

namespace OpenApi;

[Collection(PolymorphicOneOfCollection.Name)]
public class XmlDocValidatedRequestTests
{
    [Fact]
    public async Task validated_request_properties_keep_summaries_and_examples()
    {
        using var hostScope = new RequestHostScope();
        await using var app = RequestHost.Build(type => type == typeof(TicketEndpoint));
        using var client = await RequestHost.StartAsync(app);

        await foreach (var document in RequestHost.FetchDocumentTwiceAsync(client))
        {
            var body = document["paths"]!["/validated-tickets/{id}"]!["put"]!["requestBody"]!["content"]!["application/json"]!["schema"]!;
            var properties = document.ResolveSchema(body)["properties"]!;

            foreach (var (name, expected) in new[] { ("day", "\"2026-10-06\""), ("status", "1"), ("home", "{\"city\":\"Berlin\"}"), ("codes", "[\"A1\"]") })
            {
                var property = properties[name]!;
                var example = property["examples"]?[0];
                (property["description"]?.GetValue<string>()).ShouldBe($"The {name} property.");
                example.ShouldNotBeNull(name);
                example.ToJsonString().ShouldBe(expected, name);
            }
        }
    }

    public sealed class TicketRequest
    {
        public string Id { get; set; } = "";

        /// <summary>The day property.</summary>
        /// <example>2026-10-06</example>
        public DateOnly Day { get; set; }

        /// <summary>The status property.</summary>
        /// <example>1</example>
        public TicketStatus Status { get; set; }

        /// <summary>The home property.</summary>
        /// <example>{"city":"Berlin"}</example>
        public TicketAddress Home { get; set; } = new();

        /// <summary>The codes property.</summary>
        /// <example>["A1"]</example>
        public List<string>? Codes { get; set; }
    }

    public sealed class TicketAddress
    {
        public string City { get; set; } = "";
    }

    public enum TicketStatus { Open, Closed }

    public sealed class TicketValidator : Validator<TicketRequest>
    {
        public TicketValidator()
        {
            RuleFor(x => x.Day).NotEmpty();
            RuleFor(x => x.Status).IsInEnum();
            RuleFor(x => x.Home.City).NotEmpty();
            RuleFor(x => x.Codes).NotEmpty();
            RuleForEach(x => x.Codes).MaximumLength(10);
        }
    }

    public sealed class TicketEndpoint : Endpoint<TicketRequest>
    {
        public override void Configure()
        {
            Put("/validated-tickets/{id}");
            AllowAnonymous();
            Validator<TicketValidator>();
        }

        public override Task HandleAsync(TicketRequest req, CancellationToken ct)
            => Send.NoContentAsync(ct);
    }
}
