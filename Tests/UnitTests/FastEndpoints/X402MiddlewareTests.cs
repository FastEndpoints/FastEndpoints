using System.Text.Json.Nodes;
using FastEndpoints;
using FakeItEasy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Unit.FastEndpoints;

public class X402MiddlewareTests
{
    [Fact]
    public async Task RequestTimeoutsAfterX402Throws()
    {
        var defaults = new Config().X402.Defaults;
        var (network, payTo, asset) = (defaults.Network, defaults.PayTo, defaults.Asset);
        defaults.Network = "eip155:84532";
        defaults.PayTo = "0xpayto";
        defaults.Asset = "0xasset";

        try
        {
            var facilitator = A.Fake<IX402FacilitatorClient>();
            A.CallTo(() => facilitator.VerifyAsync(A<VerificationRequest>._, A<CancellationToken>._)).Returns(new VerificationResponse { IsValid = true });

            await using var services = new ServiceCollection()
                                       .AddLogging()
                                       .AddRequestTimeouts()
                                       .AddSingleton(facilitator)
                                       .AddSingleton(A.Fake<IHostApplicationLifetime>())
                                       .BuildServiceProvider();

            //the real timeout middleware, placed after x402
            var handlerRan = false;
            var app = new ApplicationBuilder(services);
            app.UseRequestTimeouts();
            app.Run(
                _ =>
                {
                    handlerRan = true;

                    return Task.CompletedTask;
                });
            var middleware = new X402Middleware(app.Build());

            var def = new EndpointDefinition(typeof(X402MiddlewareTests), typeof(EmptyRequest), typeof(object));
            def.RequirePayment("1000", "Protected endpoint");
            var ctx = new DefaultHttpContext { RequestServices = services };
            ctx.SetEndpoint(new(null, new(def, new RequestTimeoutAttribute(60000)), "test"));
            ctx.Request.Headers[X402Constants.PaymentSignatureHeader] = X402Serializer.ToBase64(
                new()
                {
                    Accepted = new()
                    {
                        Scheme = "exact",
                        Network = "eip155:84532",
                        Amount = "1000",
                        Asset = "0xasset",
                        PayTo = "0xpayto",
                        MaxTimeoutSeconds = 300
                    },
                    Payload = new JsonObject()
                },
                X402Serializer.Context.PaymentPayload);

            var ex = await Should.ThrowAsync<InvalidOperationException>(() => middleware.Invoke(ctx));

            ex.Message.ShouldBe("x402 requires UseRequestTimeouts() to be called before UseX402()!");
            ctx.Features.Get<IHttpRequestTimeoutFeature>().ShouldBeNull(); //the timeout middleware's finally ran to the end
            handlerRan.ShouldBeFalse();
            A.CallTo(() => facilitator.SettleAsync(A<SettlementRequest>._, A<CancellationToken>._)).MustNotHaveHappened();
        }
        finally
        {
            defaults.Network = network;
            defaults.PayTo = payTo;
            defaults.Asset = asset;
        }
    }
}
