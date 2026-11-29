using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Text.Json.Nodes;

namespace FastEndpoints;

sealed class X402Middleware(RequestDelegate next)
{
    internal static readonly object PipelineKey = new();

    public async Task Invoke(HttpContext ctx)
    {
        var metadata = ctx.GetEndpoint()?.Metadata.GetMetadata<EndpointDefinition>()?.X402PaymentMetadata;

        if (metadata is null)
        {
            await next(ctx);

            return;
        }

        var resolved = Resolve(metadata);
        var requirements = resolved.ToPaymentRequirements();

        if (!ctx.Request.Headers.TryGetValue(X402Constants.PaymentSignatureHeader, out var signature) || string.IsNullOrWhiteSpace(signature))
        {
            await SendPaymentRequiredAsync(ctx, resolved, requirements);

            return;
        }

        PaymentPayload payload;

        try
        {
            payload = X402Serializer.FromBase64(signature!, X402Serializer.Context.PaymentPayload);
        }
        catch
        {
            await SendPaymentRequiredAsync(ctx, resolved, requirements, "Invalid payment payload!");

            return;
        }

        var facilitator = ctx.RequestServices.GetRequiredService<IX402FacilitatorClient>();

        if (TryValidatePayload(payload, requirements, out var validationError))
        {
            await SendPaymentRequiredAsync(ctx, resolved, requirements, validationError);

            return;
        }

        var verifyRequest = new VerificationRequest { PaymentPayload = payload, PaymentRequirements = requirements };
        var verification = await facilitator.VerifyAsync(verifyRequest, ctx.RequestAborted);

        if (!verification.IsValid)
        {
            await SendPaymentRequiredAsync(ctx, resolved, requirements, verification.InvalidReason);

            return;
        }

        var requestContext = new X402RequestContext
        {
            PaymentPayload = payload,
            PaymentRequirements = requirements,
            VerificationResult = verification
        };

        ctx.SetX402RequestContext(requestContext);

        if (GetSettlementMode(metadata) == Settle.BeforeHandler)
            await SettleBeforeHandlerAsync(ctx, facilitator, requestContext, resolved);
        else
            await SettleAfterSuccessAsync(ctx, facilitator, requestContext, resolved);
    }

    async Task SettleBeforeHandlerAsync(HttpContext ctx,
                                        IX402FacilitatorClient facilitator,
                                        X402RequestContext requestContext,
                                        X402ResolvedPaymentConfig resolved)
    {
        if (!await TrySettleAsync(ctx, facilitator, requestContext, resolved, clearOnFailure: false, ctx.RequestAborted))
            return;

        await InvokeNextAsync(ctx);
    }

    async Task SettleAfterSuccessAsync(HttpContext ctx,
                                       IX402FacilitatorClient facilitator,
                                       X402RequestContext requestContext,
                                       X402ResolvedPaymentConfig resolved)
    {
        //the response is buffered and settlement depends on the handler completing, so a client disconnect must not cancel paid work or skip
        //its settlement. downstream code only sees request timeouts (or the max timeout) and the host having stopped (i.e. after kestrel's graceful drain).
        using var lifetime = new PaidRequestLifetimeFeature(ctx, resolved.MaxTimeoutSeconds);

        var originalBody = ctx.Response.Body;
        await using var bufferedBody = new BufferedResponseStream(originalBody);
        ctx.Response.Body = bufferedBody;

        try
        {
            await InvokeNextAsync(ctx);

            if (ctx.Response.StatusCode >= 400)
            {
                await bufferedBody.CopyToInnerAsync(lifetime.OriginalRequestAborted);

                return;
            }

            //the server aborted the response (e.g. Send.StreamAsync() on cancellation), so the client gets nothing to pay for
            if (lifetime.Aborted)
                return;

            //a request timeout cut the handler short, even if it swallowed the cancellation and returned a success status
            lifetime.RequestAborted.ThrowIfCancellationRequested();

            //the handler's work is done, so neither a disconnect nor a request timeout may skip its settlement
            if (!await TrySettleAsync(ctx, facilitator, requestContext, resolved, clearOnFailure: true, lifetime.AppStopped))
                return;

            await bufferedBody.CopyToInnerAsync(CancellationToken.None); //payment is settled, so the response must be delivered if the client is still there
        }
        catch (OperationCanceledException) when (lifetime.MaxTimeoutReached && !ctx.Response.HasStarted)
        {
            //same outcome as a UseRequestTimeouts() timeout
            ctx.Response.Clear();
            ctx.Response.StatusCode = StatusCodes.Status504GatewayTimeout;
        }
        finally
        {
            ctx.Response.Body = originalBody;
        }
    }

    //the pipeline key lets Endpoint.ExecAsync run a paid endpoint, so it must only be present while next() runs
    async Task InvokeNextAsync(HttpContext ctx)
    {
        ctx.Items[PipelineKey] = true;

        try
        {
            await next(ctx);
        }
        finally
        {
            ctx.Items.Remove(PipelineKey);
        }
    }

    static X402ResolvedPaymentConfig Resolve(X402PaymentMetadata metadata)
    {
        var defaults = Cfg.X402Opts.Defaults;
        defaults.ThrowIfIncomplete();

        var scheme = metadata.Scheme ?? defaults.Scheme;

        if (!string.Equals(scheme, X402Constants.ExactScheme, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only the 'exact' x402 scheme is currently supported!");

        return new()
        {
            Scheme = scheme,
            Price = metadata.Price,
            Description = metadata.Description,
            Network = metadata.Network ?? defaults.Network!,
            PayTo = metadata.PayTo ?? defaults.PayTo!,
            Asset = metadata.Asset ?? defaults.Asset!,
            MimeType = metadata.MimeType ?? defaults.MimeType,
            MaxTimeoutSeconds = metadata.MaxTimeoutSeconds ?? defaults.MaxTimeoutSeconds,
            Extra = Merge(defaults.Extra, metadata.Extra),
            Extensions = Merge(defaults.Extensions, metadata.Extensions)
        };
    }

    static Settle GetSettlementMode(X402PaymentMetadata metadata)
        => metadata.SettlementMode ?? Cfg.X402Opts.SettlementMode;

    static JsonObject? Merge(JsonObject? left, JsonObject? right)
    {
        if (left is null && right is null)
            return null;

        var merged = left?.DeepClone().AsObject() ?? [];

        if (right is null)
            return merged;

        foreach (var kvp in right)
            merged[kvp.Key] = kvp.Value?.DeepClone();

        return merged;
    }

    static bool TryValidatePayload(PaymentPayload payload, PaymentRequirements requirements, out string? error)
    {
        error = null;

        if (payload.X402Version != X402Constants.Version)
        {
            error = "invalid_x402_version";

            return true;
        }

        if (!MatchesRequirements(payload.Accepted, requirements))
        {
            error = "invalid_payment_requirements";

            return true;
        }

        if (payload.Payload is null || !payload.Payload.TryGetPropertyValue("authorization", out var authorizationNode) || authorizationNode is null)
            return false;

        if (authorizationNode is not JsonObject authorization ||
            !TryGetString(authorization, "to", out var to) ||
            !TryGetString(authorization, "value", out var value) ||
            !TryGetString(authorization, "validAfter", out var validAfterRaw) ||
            !TryGetString(authorization, "validBefore", out var validBeforeRaw) ||
            !long.TryParse(validAfterRaw, NumberStyles.None, CultureInfo.InvariantCulture, out var validAfter) ||
            !long.TryParse(validBeforeRaw, NumberStyles.None, CultureInfo.InvariantCulture, out var validBefore))
        {
            error = "invalid_payload";

            return true;
        }

        if (!string.Equals(to, requirements.PayTo, StringComparison.Ordinal))
        {
            error = "invalid_exact_evm_payload_recipient_mismatch";

            return true;
        }

        if (!string.Equals(value, requirements.Amount, StringComparison.Ordinal))
        {
            error = "invalid_exact_evm_payload_authorization_value_mismatch";

            return true;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        if (now < validAfter)
        {
            error = "invalid_exact_evm_payload_authorization_valid_after";

            return true;
        }

        if (now > validBefore)
        {
            error = "invalid_exact_evm_payload_authorization_valid_before";

            return true;
        }

        return false;
    }

    static bool MatchesRequirements(PaymentRequirements accepted, PaymentRequirements required)
        => string.Equals(accepted.Scheme, required.Scheme, StringComparison.Ordinal) &&
           string.Equals(accepted.Network, required.Network, StringComparison.Ordinal) &&
           string.Equals(accepted.Amount, required.Amount, StringComparison.Ordinal) &&
           string.Equals(accepted.Asset, required.Asset, StringComparison.Ordinal) &&
           string.Equals(accepted.PayTo, required.PayTo, StringComparison.Ordinal) &&
           accepted.MaxTimeoutSeconds == required.MaxTimeoutSeconds;

    static bool TryGetString(JsonObject obj, string propertyName, out string? value)
    {
        value = null;

        if (!obj.TryGetPropertyValue(propertyName, out var node) || node is null)
            return false;

        value = node.GetValue<string>();

        return true;
    }

    //records the settlement and writes the PAYMENT-RESPONSE header. sends a 402 and returns false if settlement failed.
    static async Task<bool> TrySettleAsync(HttpContext ctx,
                                           IX402FacilitatorClient facilitator,
                                           X402RequestContext requestContext,
                                           X402ResolvedPaymentConfig config,
                                           bool clearOnFailure,
                                           CancellationToken ct)
    {
        var settlement = await facilitator.SettleAsync(
                             new() { PaymentPayload = requestContext.PaymentPayload, PaymentRequirements = requestContext.PaymentRequirements },
                             ct);
        requestContext.SettlementResult = settlement;

        if (!settlement.Success && clearOnFailure)
            ctx.Response.Clear();

        ctx.Response.Headers[X402Constants.PaymentResponseHeader] = X402Serializer.ToBase64(settlement, X402Serializer.Context.SettlementResponse);

        if (settlement.Success)
            return true;

        await SendPaymentRequiredAsync(ctx, config, requestContext.PaymentRequirements, settlement.ErrorReason);

        return false;
    }

    static async Task SendPaymentRequiredAsync(HttpContext ctx, X402ResolvedPaymentConfig config, PaymentRequirements requirements, string? error = null)
    {
        var paymentRequired = new PaymentRequiredResponse
        {
            Error = string.IsNullOrWhiteSpace(error) ? "Payment required!" : error,
            Resource = new()
            {
                Url = ctx.Request.GetDisplayUrl(),
                Description = config.Description,
                MimeType = config.MimeType
            },
            Accepts = [requirements],
            Extensions = config.Extensions?.DeepClone().AsObject()
        };

        ctx.Response.StatusCode = 402;
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers[X402Constants.PaymentRequiredHeader] = X402Serializer.ToBase64(paymentRequired, X402Serializer.Context.PaymentRequiredResponse);
        await ctx.Response.StartAsync(ctx.RequestAborted);
    }

    sealed class PaidRequestLifetimeFeature : IHttpRequestLifetimeFeature, IDisposable
    {
        readonly HttpContext _ctx;
        readonly IHttpRequestLifetimeFeature? _original;
        readonly CancellationTokenSource? _cts;
        readonly CancellationTokenSource? _maxTimeout;
        bool _timeoutFeatureSeen;
        CancellationToken _requestAborted;

        //the replaced RequestAborted token. it fires on a client disconnect, and also on a request timeout if UseRequestTimeouts() runs earlier.
        public CancellationToken OriginalRequestAborted { get; }

        //whether the server aborted the request via HttpContext.Abort()
        public bool Aborted { get; private set; }

        public CancellationToken AppStopped { get; }

        //whether the max timeout that stands in for a missing request timeout has fired
        public bool MaxTimeoutReached => _maxTimeout?.IsCancellationRequested is true;

        public CancellationToken RequestAborted
        {
            get => _requestAborted;
            set
            {
                //UseRequestTimeouts() adds its feature before setting this token. after UseX402(), its timeout is invisible to the settlement check, so a
                //handler that swallows it would have a cut-short response charged. throws only once, so its finally can still restore the token.
                if (!_timeoutFeatureSeen && _ctx.Features.Get<IHttpRequestTimeoutFeature>() is not null)
                {
                    _timeoutFeatureSeen = true;

                    throw new InvalidOperationException("x402 requires UseRequestTimeouts() to be called before UseX402()!");
                }

                _requestAborted = value;
            }
        }

        //replaces the request lifetime feature until disposed
        public PaidRequestLifetimeFeature(HttpContext ctx, int maxTimeoutSeconds)
        {
            _ctx = ctx;
            _original = ctx.Features.Get<IHttpRequestLifetimeFeature>();
            OriginalRequestAborted = ctx.RequestAborted;
            AppStopped = ctx.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;

            var timeoutFeature = ctx.Features.Get<IHttpRequestTimeoutFeature>();
            _timeoutFeatureSeen = timeoutFeature is not null;
            var requestTimeout = timeoutFeature?.RequestTimeoutToken ?? CancellationToken.None;

            //a disconnect no longer stops the handler, so without a request timeout, the max timeout advertised to buyers bounds it
            if (!requestTimeout.CanBeCanceled && maxTimeoutSeconds > 0)
            {
                _maxTimeout = new(TimeSpan.FromMilliseconds(Math.Min(maxTimeoutSeconds * 1000L, uint.MaxValue - 1L)));
                requestTimeout = _maxTimeout.Token;
            }

            _cts = requestTimeout.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(AppStopped, requestTimeout) : null;
            RequestAborted = _cts?.Token ?? AppStopped;
            ctx.Features.Set<IHttpRequestLifetimeFeature>(this);
        }

        public void Abort()
        {
            Aborted = true;
            _original?.Abort();
        }

        public void Dispose()
        {
            _ctx.Features.Set(_original);
            _cts?.Dispose();
            _maxTimeout?.Dispose();
        }
    }
}