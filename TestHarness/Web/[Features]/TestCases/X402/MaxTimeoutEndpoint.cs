namespace TestCases.X402;

sealed class MaxTimeoutEndpoint : EndpointWithoutRequest<Response>
{
    public override void Configure()
    {
        Get("/test-cases/x402/max-timeout");
        AllowAnonymous();
        RequirePayment("1000", "Protected max timeout endpoint", o => o.MaxTimeoutSeconds = 1); //no request timeout, so this bounds the handler
        Description(x => x.ExcludeFromDescription());
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(30000, ct);
        }
        catch (OperationCanceledException) when (Query<bool>("swallowTimeout", false))
        {
            return; //ends quietly with a success status (204), like Send.EventStreamAsync() does when cancelled
        }

        await Send.OkAsync(new() { Message = "success" }, ct);
    }
}
