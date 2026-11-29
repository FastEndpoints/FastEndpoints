using System.Collections.Concurrent;

namespace TestCases.X402;

sealed class ServerAbortEndpoint : EndpointWithoutRequest<Response>
{
    //completed once the request has finished, so a test can check that nothing was settled
    internal static readonly ConcurrentDictionary<string, TaskCompletionSource> Completions = new();

    public override void Configure()
    {
        Get("/test-cases/x402/server-abort");
        AllowAnonymous();
        RequirePayment("1000", "Protected server abort endpoint");
        Description(x => x.ExcludeFromDescription());
    }

    public override Task HandleAsync(CancellationToken ct)
    {
        var completion = Completions[Query<string>("id")!];
        HttpContext.Response.OnCompleted(
            () =>
            {
                completion.TrySetResult();

                return Task.CompletedTask;
            });
        HttpContext.Abort(); //like Send.StreamAsync() does when cancelled mid-copy

        return Send.OkAsync(new() { Message = "success" }, ct);
    }
}
