using System.Net;

namespace OpenApi;

public sealed partial class ResponseContractTests
{
    [Fact]
    public async Task a_cached_factory_does_not_share_installation_or_schema_state()
    {
        await using var other = (IAsyncLifetime)new Host();
        var fixture = (Host)other;
        app.Document = Orders.Replace("\"integer\"", "\"string\"");
        await other.InitializeAsync();
        fixture.Server.ShouldBeSameAs(app.Server);
        const string path = "/api/admin/login/ver1";
        await Fails(() => fixture.Client.PostAsync(path, null), SchemaViolation);
        using var response = await app.Client.PostAsync(path, null);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task failed_installation_releases_the_marker_without_disposing_the_default()
    {
        await using var other = (IAsyncLifetime)new Host();
        var fixture = (Host)other;
        app.Document = "not JSON";
        await Fails(() => other.InitializeAsync().AsTask(), Setup);
        var original = fixture.Client;
        original.DefaultRequestHeaders.Add("X-Custom", "custom");
        await Fails(() => fixture.EnableResponseContractValidationAsync().AsTask(), Setup);
        fixture.Client.ShouldBeSameAs(original);
        original.DefaultRequestHeaders.Clear();
        app.Document = Orders;
        await fixture.EnableResponseContractValidationAsync();
        await Should.ThrowAsync<ObjectDisposedException>(() => original.GetAsync("/"));
        using var response = await fixture.Client.PostAsync("/api/admin/login/ver1", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task loading_does_not_follow_redirects_or_replace_the_original_client()
    {
        var original = app.Client;
        foreach (var path in new[] { "/redirect", "/unauthorized" })
        {
            var error = await Fails(() => app.LoadResponseContractAsync(path).AsTask(), Setup);
            error.Message.ShouldContain(path == "/redirect" ? "302" : "401");
        }

        app.Document = Orders;
        await Fails(() => app.LoadResponseContractAsync("/openapi/v1.json?ambiguous").AsTask(), Setup);
        await Fails(() => app.LoadResponseContractAsync(maxDocumentBytes: 16).AsTask(), LimitExceeded);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var pending = app.LoadResponseContractAsync("/slow", cts.Token).AsTask();
        await app.FetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(3)));
        app.Client.ShouldBeSameAs(original);
    }

    [Fact]
    public async Task existing_bypass_handlers_still_reach_middleware()
    {
        app.Document = """{"openapi":"3.2.0","paths":{"/private":{"get":{"responses":{"401":{}}}}}}""";
        var contract = await app.LoadResponseContractAsync();
        using var client = app.CreateClient(contract.CreateClientOptions(o =>
        {
            o.ThrottleBypassHeaderName = "X-Bypass";
            o.BypassCaching = true;
        }));
        using var result = await client.GetAsync("/private");
        result.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        result.Headers.GetValues("X-Bypassed").Single().ShouldBe("true");
        (await result.Content.ReadAsByteArrayAsync()).ShouldBeEmpty();
    }
}