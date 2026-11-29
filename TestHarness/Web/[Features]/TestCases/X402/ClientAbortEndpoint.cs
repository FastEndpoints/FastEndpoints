using System.Collections.Concurrent;

namespace TestCases.X402;

abstract class ClientAbortEndpointBase : EndpointWithoutRequest<Response>
{
    //lets a test disconnect the client while the handler runs, then let the handler finish
    internal static readonly ConcurrentDictionary<string, (TaskCompletionSource Started, TaskCompletionSource Release)> Requests = new();

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (started, release) = Requests[Query<string>("id")!];
        started.SetResult();
        await release.Task.WaitAsync(ct);
        await Send.OkAsync(new() { Message = "success" }, ct);
    }
}

sealed class ClientAbortEndpoint : ClientAbortEndpointBase
{
    public override void Configure()
    {
        Get("/test-cases/x402/client-abort");
        AllowAnonymous();
        RequirePayment("1000", "Protected client abort endpoint");
        Description(x => x.ExcludeFromDescription());
    }
}

sealed class ClientAbortWithRequestTimeoutEndpoint : ClientAbortEndpointBase
{
    public override void Configure()
    {
        Get("/test-cases/x402/client-abort-request-timeout");
        AllowAnonymous();
        RequirePayment("1000", "Protected client abort endpoint with a request timeout");
        Options(x => x.WithRequestTimeout(TimeSpan.FromSeconds(30)));
        Description(x => x.ExcludeFromDescription());
    }
}
