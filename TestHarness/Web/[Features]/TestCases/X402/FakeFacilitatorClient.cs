using System.Collections.Concurrent;

namespace TestCases.X402;

sealed class FakeFacilitatorClient : IX402FacilitatorClient
{
    static readonly ConcurrentDictionary<string, TaskCompletionSource> _settlements = new();

    //payment tokens starting with this prefix are valid and their settlement can be awaited via TrackSettlement()
    internal const string TrackedTokenPrefix = "tracked-";

    internal static Task TrackSettlement(string payToken)
        => _settlements.GetOrAdd(payToken, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    static (bool Verifies, bool Settles, int SettleDelayMs) Behavior(string? payToken)
        => payToken switch
        {
            "valid" or "settle-first" => (true, true, 0),
            "settle-fails" => (true, false, 0),
            "slow-settle" => (true, true, 2000), //outlasts the request timeout of the request-timeout endpoint
            _ when payToken?.StartsWith(TrackedTokenPrefix, StringComparison.Ordinal) is true => (true, true, 0),
            _ => (false, false, 0)
        };

    public Task<VerificationResponse> VerifyAsync(VerificationRequest request, CancellationToken ct)
    {
        if (request.X402Version != 2)
            return Task.FromResult(new VerificationResponse { IsValid = false, InvalidReason = "invalid_x402_version" });

        var payToken = request.PaymentPayload.Payload?["testToken"]?.GetValue<string>();

        return Task.FromResult(
            Behavior(payToken).Verifies
                ? new() { IsValid = true, Payer = "0xpayer" }
                : new VerificationResponse { IsValid = false, InvalidReason = "invalid_test_payment" });
    }

    public async Task<SettlementResponse> SettleAsync(SettlementRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); //the real http client fails on a cancelled token

        if (request.X402Version != 2)
            return new() { Success = false, ErrorReason = "invalid_x402_version" };

        var payToken = request.PaymentPayload.Payload?["testToken"]?.GetValue<string>();

        var behavior = Behavior(payToken);

        if (behavior.SettleDelayMs > 0)
            await Task.Delay(behavior.SettleDelayMs, ct);

        if (payToken is not null && _settlements.TryGetValue(payToken, out var settlement))
            settlement.TrySetResult();

        return behavior.Settles
                   ? new()
                   {
                       Success = true,
                       Transaction = "0xtx",
                       Network = request.PaymentRequirements.Network,
                       Payer = "0xpayer"
                   }
                   : new SettlementResponse { Success = false, ErrorReason = "settlement_failed" };
    }
}
