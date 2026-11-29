using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using TestCases.X402;

namespace SecurityTests;

public class X402Tests(Sut app) : TestBase<Sut>
{
    [Fact]
    public async Task MissingPaymentHeaderReturns402WithPaymentRequiredHeader()
    {
        using var rsp = await app.GuestClient.GetAsync("/api/test-cases/x402/success");

        rsp.StatusCode.ShouldBe((HttpStatusCode)402);
        rsp.Headers.TryGetValues("PAYMENT-REQUIRED", out var values).ShouldBeTrue();

        var paymentRequired = Decode(values!.Single());
        paymentRequired.GetProperty("x402Version").GetInt32().ShouldBe(2);
        paymentRequired.GetProperty("resource").GetProperty("description").GetString().ShouldBe("Protected success endpoint");
        paymentRequired.GetProperty("accepts")[0].GetProperty("amount").GetString().ShouldBe("1000");
        paymentRequired.GetProperty("accepts")[0].GetProperty("network").GetString().ShouldBe("eip155:84532");
        paymentRequired.GetProperty("accepts")[0].GetProperty("payTo").GetString().ShouldBe("0xdefault");
    }

    [Fact]
    public async Task SuccessfulProtectedRequestSettlesAfterHandlerSuccess()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/success");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature("valid", "1000", "eip155:84532", "0xdefault", "0xasset"));

        using var rsp = await app.GuestClient.SendAsync(req);
        var body = await rsp.Content.ReadAsStringAsync();

        rsp.IsSuccessStatusCode.ShouldBeTrue();
        body.ShouldContain("success");
        rsp.Headers.TryGetValues("PAYMENT-RESPONSE", out var values).ShouldBeTrue();

        var paymentResponse = Decode(values!.Single());
        paymentResponse.GetProperty("success").GetBoolean().ShouldBeTrue();
        paymentResponse.GetProperty("transaction").GetString().ShouldBe("0xtx");
        paymentResponse.GetProperty("network").GetString().ShouldBe("eip155:84532");
    }

    [Fact]
    public async Task FailedHandlerDoesNotSettleInDefaultMode()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/failure");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature("valid", "1000", "eip155:84532", "0xdefault", "0xasset"));

        using var rsp = await app.GuestClient.SendAsync(req);
        var body = await rsp.Content.ReadAsStringAsync();

        rsp.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        body.ShouldContain("failure");
        rsp.Headers.Contains("PAYMENT-RESPONSE").ShouldBeFalse();
    }

    [Theory, InlineData("client-abort"), InlineData("client-abort-request-timeout")]
    public async Task ClientDisconnectDuringHandlerStillSettlesInDefaultMode(string route)
    {
        var id = Guid.NewGuid().ToString("N");
        var settled = FakeFacilitatorClient.TrackSettlement($"{FakeFacilitatorClient.TrackedTokenPrefix}{id}");
        var (started, release) = ClientAbortEndpointBase.Requests[id] = (new(TaskCreationOptions.RunContinuationsAsynchronously),
                                                                          new(TaskCreationOptions.RunContinuationsAsynchronously));

        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/test-cases/x402/{route}?id={id}");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature($"{FakeFacilitatorClient.TrackedTokenPrefix}{id}", "1000", "eip155:84532", "0xdefault", "0xasset"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var send = app.GuestClient.SendAsync(req, cts.Token);

        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await cts.CancelAsync();
        }
        finally
        {
            release.TrySetResult(); //the handler ignores the disconnect, so it would otherwise outlive the test
        }

        await Should.ThrowAsync<TaskCanceledException>(() => send.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await settled.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ServerAbortDuringHandlerDoesNotSettleInDefaultMode()
    {
        var id = Guid.NewGuid().ToString("N");
        var settled = FakeFacilitatorClient.TrackSettlement($"{FakeFacilitatorClient.TrackedTokenPrefix}{id}");
        var completed = ServerAbortEndpoint.Completions[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/test-cases/x402/server-abort?id={id}");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature($"{FakeFacilitatorClient.TrackedTokenPrefix}{id}", "1000", "eip155:84532", "0xdefault", "0xasset"));

        await Should.ThrowAsync<Exception>(() => app.GuestClient.SendAsync(req, TestContext.Current.CancellationToken));
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        settled.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task RequestTimeoutStillCancelsHandlerAndSkipsSettlementInDefaultMode()
    {
        var payToken = $"{FakeFacilitatorClient.TrackedTokenPrefix}{Guid.NewGuid():N}";
        var settled = FakeFacilitatorClient.TrackSettlement(payToken);

        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/request-timeout?handlerDelayMs=30000");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature(payToken, "1000", "eip155:84532", "0xdefault", "0xasset"));

        using var rsp = await app.GuestClient.SendAsync(req, TestContext.Current.CancellationToken);

        rsp.StatusCode.ShouldBe(HttpStatusCode.GatewayTimeout);
        rsp.Headers.Contains("PAYMENT-RESPONSE").ShouldBeFalse();
        settled.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task RequestTimeoutSwallowedByHandlerStillSkipsSettlementInDefaultMode()
    {
        var payToken = $"{FakeFacilitatorClient.TrackedTokenPrefix}{Guid.NewGuid():N}";
        var settled = FakeFacilitatorClient.TrackSettlement(payToken);

        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/request-timeout?handlerDelayMs=30000&swallowTimeout=true");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature(payToken, "1000", "eip155:84532", "0xdefault", "0xasset"));

        using var rsp = await app.GuestClient.SendAsync(req, TestContext.Current.CancellationToken);

        rsp.StatusCode.ShouldBe(HttpStatusCode.GatewayTimeout);
        rsp.Headers.Contains("PAYMENT-RESPONSE").ShouldBeFalse();
        settled.IsCompleted.ShouldBeFalse();
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task MaxTimeoutCancelsHandlerAndSkipsSettlementWithoutRequestTimeout(bool swallowTimeout)
    {
        var payToken = $"{FakeFacilitatorClient.TrackedTokenPrefix}{Guid.NewGuid():N}";
        var settled = FakeFacilitatorClient.TrackSettlement(payToken);

        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/test-cases/x402/max-timeout?swallowTimeout={swallowTimeout}");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature(payToken, "1000", "eip155:84532", "0xdefault", "0xasset", maxTimeoutSeconds: 1));

        using var rsp = await app.GuestClient.SendAsync(req, TestContext.Current.CancellationToken);

        rsp.StatusCode.ShouldBe(HttpStatusCode.GatewayTimeout);
        rsp.Headers.Contains("PAYMENT-RESPONSE").ShouldBeFalse();
        settled.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task RequestTimeoutDuringSettlementStillDeliversSettledResponse()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/request-timeout?handlerDelayMs=0");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature("slow-settle", "1000", "eip155:84532", "0xdefault", "0xasset"));

        using var rsp = await app.GuestClient.SendAsync(req, TestContext.Current.CancellationToken);
        var body = await rsp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        rsp.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.ShouldContain("success");
        Decode(rsp.Headers.GetValues("PAYMENT-RESPONSE").Single()).GetProperty("success").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task FailedSettlementAfterHandlerSuccessReturns402()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/success");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature("settle-fails", "1000", "eip155:84532", "0xdefault", "0xasset"));

        using var rsp = await app.GuestClient.SendAsync(req, TestContext.Current.CancellationToken);
        var body = await rsp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        rsp.StatusCode.ShouldBe((HttpStatusCode)402);
        body.ShouldNotContain("success");
        Decode(rsp.Headers.GetValues("PAYMENT-RESPONSE").Single()).GetProperty("success").GetBoolean().ShouldBeFalse();
        Decode(rsp.Headers.GetValues("PAYMENT-REQUIRED").Single()).GetProperty("error").GetString().ShouldBe("settlement_failed");
    }

    [Fact]
    public async Task FailedSettlementBeforeHandlerReturns402WithoutRunningHandler()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/pre-settled");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature("settle-fails", "1000", "eip155:84532", "0xdefault", "0xasset"));

        using var rsp = await app.GuestClient.SendAsync(req, TestContext.Current.CancellationToken);
        var body = await rsp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        rsp.StatusCode.ShouldBe((HttpStatusCode)402);
        body.ShouldNotContain("pre-settled");
        Decode(rsp.Headers.GetValues("PAYMENT-RESPONSE").Single()).GetProperty("success").GetBoolean().ShouldBeFalse();
        Decode(rsp.Headers.GetValues("PAYMENT-REQUIRED").Single()).GetProperty("error").GetString().ShouldBe("settlement_failed");
    }

    [Fact]
    public async Task EndpointOverridesAreAppliedToPaymentRequirements()
    {
        using var rsp = await app.GuestClient.GetAsync("/api/test-cases/x402/override");

        rsp.StatusCode.ShouldBe((HttpStatusCode)402);
        var paymentRequired = Decode(rsp.Headers.GetValues("PAYMENT-REQUIRED").Single());
        var accept = paymentRequired.GetProperty("accepts")[0];

        accept.GetProperty("amount").GetString().ShouldBe("2500");
        accept.GetProperty("network").GetString().ShouldBe("eip155:999999");
        accept.GetProperty("payTo").GetString().ShouldBe("0xoverride");
        accept.GetProperty("asset").GetString().ShouldBe("0xoverride-asset");
        paymentRequired.GetProperty("resource").GetProperty("mimeType").GetString().ShouldBe("application/custom+json");
        paymentRequired.GetProperty("extensions").GetProperty("bazaar").GetProperty("discoverable").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task EndpointCanOptIntoSettleBeforeHandler()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/pre-settled");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature("settle-first", "1000", "eip155:84532", "0xdefault", "0xasset"));

        using var rsp = await app.GuestClient.SendAsync(req);

        rsp.IsSuccessStatusCode.ShouldBeTrue();
        rsp.Headers.Contains("PAYMENT-RESPONSE").ShouldBeTrue();

        var paymentResponse = Decode(rsp.Headers.GetValues("PAYMENT-RESPONSE").Single());
        paymentResponse.GetProperty("transaction").GetString().ShouldBe("0xtx");
    }

    [Fact]
    public async Task SettlementModeOverrideIsNotLeakedToPaymentRequirements()
    {
        using var rsp = await app.GuestClient.GetAsync("/api/test-cases/x402/pre-settled");

        rsp.StatusCode.ShouldBe((HttpStatusCode)402);

        var paymentRequired = Decode(rsp.Headers.GetValues("PAYMENT-REQUIRED").Single());
        var accept = paymentRequired.GetProperty("accepts")[0];

        if (accept.TryGetProperty("extra", out var extra))
            extra.TryGetProperty("settlementMode", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task InvalidPaymentPayloadDoesNotSetPaymentResponseHeader()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/success");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature("invalid", "1000", "eip155:84532", "0xdefault", "0xasset"));

        using var rsp = await app.GuestClient.SendAsync(req);

        rsp.StatusCode.ShouldBe((HttpStatusCode)402);
        rsp.Headers.Contains("PAYMENT-RESPONSE").ShouldBeFalse();

        var paymentRequired = Decode(rsp.Headers.GetValues("PAYMENT-REQUIRED").Single());
        paymentRequired.GetProperty("error").GetString().ShouldBe("invalid_test_payment");
    }

    [Fact]
    public async Task PaymentPayloadResourceIsOptional()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/success");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature("valid", "1000", "eip155:84532", "0xdefault", "0xasset", includeResource: false));

        using var rsp = await app.GuestClient.SendAsync(req);

        rsp.IsSuccessStatusCode.ShouldBeTrue();
        rsp.Headers.Contains("PAYMENT-RESPONSE").ShouldBeTrue();
    }

    [Fact]
    public async Task MismatchedAcceptedRequirementIsRejectedBeforeSettlement()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/success");
        req.Headers.Add("PAYMENT-SIGNATURE", PaymentSignature("valid", "999", "eip155:84532", "0xdefault", "0xasset"));

        using var rsp = await app.GuestClient.SendAsync(req);

        rsp.StatusCode.ShouldBe((HttpStatusCode)402);
        rsp.Headers.Contains("PAYMENT-RESPONSE").ShouldBeFalse();

        var paymentRequired = Decode(rsp.Headers.GetValues("PAYMENT-REQUIRED").Single());
        paymentRequired.GetProperty("error").GetString().ShouldBe("invalid_payment_requirements");
    }

    [Fact]
    public async Task FutureAuthorizationWindowIsRejectedBeforeSettlement()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/success");
        req.Headers.Add(
            "PAYMENT-SIGNATURE",
            PaymentSignature(
                "valid",
                "1000",
                "eip155:84532",
                "0xdefault",
                "0xasset",
                validAfter: DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(),
                validBefore: DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds()));

        using var rsp = await app.GuestClient.SendAsync(req);

        rsp.StatusCode.ShouldBe((HttpStatusCode)402);

        var paymentRequired = Decode(rsp.Headers.GetValues("PAYMENT-REQUIRED").Single());
        paymentRequired.GetProperty("error").GetString().ShouldBe("invalid_exact_evm_payload_authorization_valid_after");
    }

    [Fact]
    public async Task ExpiredAuthorizationWindowIsRejectedBeforeSettlement()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/test-cases/x402/success");
        req.Headers.Add(
            "PAYMENT-SIGNATURE",
            PaymentSignature(
                "valid",
                "1000",
                "eip155:84532",
                "0xdefault",
                "0xasset",
                validAfter: DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds(),
                validBefore: DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds()));

        using var rsp = await app.GuestClient.SendAsync(req);

        rsp.StatusCode.ShouldBe((HttpStatusCode)402);

        var paymentRequired = Decode(rsp.Headers.GetValues("PAYMENT-REQUIRED").Single());
        paymentRequired.GetProperty("error").GetString().ShouldBe("invalid_exact_evm_payload_authorization_valid_before");
    }

    static JsonElement Decode(string value)
        => JsonDocument.Parse(Convert.FromBase64String(value)).RootElement.Clone();

    static string PaymentSignature(string token,
                                   string amount,
                                   string network,
                                   string payTo,
                                   string asset,
                                   bool includeResource = true,
                                   long? validAfter = null,
                                   long? validBefore = null,
                                   int maxTimeoutSeconds = 300)
    {
        validAfter ??= DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds();
        validBefore ??= DateTimeOffset.UtcNow.AddMinutes(4).ToUnixTimeSeconds();

        var payload = new JsonObject
        {
            ["x402Version"] = 2,
            ["accepted"] = new JsonObject
            {
                ["scheme"] = "exact",
                ["network"] = network,
                ["amount"] = amount,
                ["asset"] = asset,
                ["payTo"] = payTo,
                ["maxTimeoutSeconds"] = maxTimeoutSeconds
            },
            ["payload"] = new JsonObject
            {
                ["testToken"] = token,
                ["authorization"] = new JsonObject
                {
                    ["from"] = "0xpayer",
                    ["to"] = payTo,
                    ["value"] = amount,
                    ["validAfter"] = validAfter.Value.ToString(),
                    ["validBefore"] = validBefore.Value.ToString(),
                    ["nonce"] = "0xnonce"
                }
            }
        };

        if (includeResource)
        {
            payload["resource"] = new JsonObject
            {
                ["url"] = "https://test.local/resource",
                ["description"] = "test",
                ["mimeType"] = "application/json"
            };
        }

        return Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(payload));
    }
}
