namespace TestCases.X402;

sealed class RequestTimeoutEndpoint : EndpointWithoutRequest<Response>
{
    public override void Configure()
    {
        Get("/test-cases/x402/request-timeout");
        AllowAnonymous();
        RequirePayment("1000", "Protected request timeout endpoint");
        Options(x => x.WithRequestTimeout(TimeSpan.FromSeconds(1)));
        Description(x => x.ExcludeFromDescription());
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(Query<int>("handlerDelayMs", false), ct);
        }
        catch (OperationCanceledException) when (Query<bool>("swallowTimeout", false))
        {
            return; //ends quietly with a success status (204), like Send.EventStreamAsync() does when cancelled
        }

        await Send.OkAsync(new() { Message = "success" }, ct);
    }
}
