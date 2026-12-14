using FluentValidation;

namespace NativeAotChecker.Endpoints.Json;

public sealed class PartialUpdateRequest
{
    public Patch<string> DisplayName { get; set; }
    public Patch<string?> Nickname { get; set; }
    public Patch<int> Count { get; set; }
    public Patch<bool> Active { get; set; }
    public Patch<List<PatchAddress>> Addresses { get; set; }
}

public sealed class PatchAddress
{
    public string City { get; set; }
}

public sealed class PartialUpdateValidator : Validator<PartialUpdateRequest>
{
    public PartialUpdateValidator()
    {
        RuleForPatch(x => x.DisplayName).NotEmpty();
    }
}

public sealed class PartialUpdateEndpoint : Endpoint<PartialUpdateRequest, PartialUpdateRequest>
{
    public override void Configure()
    {
        Patch("partial-update");
        AllowAnonymous();
    }

    public override Task HandleAsync(PartialUpdateRequest req, CancellationToken ct)
        => Send.OkAsync(req, ct);
}