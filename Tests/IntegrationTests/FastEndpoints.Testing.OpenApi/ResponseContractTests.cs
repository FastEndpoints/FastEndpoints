using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FastEndpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace OpenApi;

[CollectionDefinition(nameof(ResponseContractTests), DisableParallelization = true)]
public sealed class ResponseContractCollection;

[Collection(nameof(ResponseContractTests))]
public sealed partial class ResponseContractTests(ResponseContractTests.Host app) : IClassFixture<ResponseContractTests.Host>
{
    const string Orders = """
        {"openapi":"3.1.1","paths":{
          "/api/admin/login/ver1":{"post":{"responses":{"201":{"content":{"application/json":{"schema":{
            "properties":{"id":{"type":"integer"}},"required":["id"]}}}}}}},
          "/redirect":{"post":{"responses":{"302":{}}}},
          "/target":{"get":{"responses":{"200":{"content":{"application/json":{"schema":{"const":true}}}}}}}
        }}
        """;

    public sealed class Host : AppFixture<Web.Program>, IStartupFilter
    {
        public string Document = Orders;
        public int Calls;
        public int Fetches;
        public TaskCompletionSource FetchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override void ConfigureServices(IServiceCollection services)
            => services.AddSingleton<IStartupFilter>(this);

        protected override async ValueTask SetupAsync()
        {
            await this.EnableResponseContractValidationAsync();
        }

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
            => builder =>
            {
                builder.Run(async ctx =>
                {
                    Calls++;
                    var rsp = ctx.Response;
                    switch (ctx.Request.Path.Value)
                    {
                        case "/openapi/v1.json":
                            Fetches++;
                            rsp.ContentType = ctx.Request.Query.ContainsKey("ambiguous")
                                                  ? "application/json; charset=utf-8; charset=utf-16"
                                                  : "application/json";
                            await rsp.WriteAsync(Document);

                            return;
                        case "/slow":
                            FetchStarted.TrySetResult();
                            await Task.Delay(Timeout.Infinite, ctx.RequestAborted);

                            return;
                        case "/redirect":
                            rsp.Cookies.Append("session", "active");
                            rsp.Redirect("/target");

                            return;
                        case "/target":
                            await rsp.WriteAsJsonAsync(ctx.Request.Cookies.ContainsKey("session"));

                            return;
                        case "/api/admin/login/ver1":
                            rsp.StatusCode = 201;
                            rsp.ContentType = "application/json";
                            rsp.Headers["X-Order"] = "test";
                            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
                            if (ctx.Request.Headers.ContainsKey("bad"))
                                options.NumberHandling = JsonNumberHandling.WriteAsString;
                            await rsp.WriteAsJsonAsync(new { Id = 1 }, options);

                            return;
                        default:
                            rsp.StatusCode = 401;
                            if (ctx.Request.Headers.ContainsKey("X-Bypass") && ctx.Request.Headers.CacheControl == "no-cache" &&
                                ctx.Request.Query.ContainsKey("fe_anti_cache_token"))
                                rsp.Headers["X-Bypassed"] = "true";

                            return;
                    }
                });
            };
    }

    sealed record Order([property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] int Id);

    [Fact]
    public async Task validates_wire_values_once_before_raw_routeless_and_empty_response_reads()
    {
        const string path = "/api/admin/login/ver1";
        var before = app.Calls;
        using var ordinary = app.CreateClient();
        var (response, order) = await app.Client.POSTAsync<Admin.Login.Endpoint_V1, Admin.Login.Request, Order>(new());
        using (response)
        using (var raw = await app.Client.PostAsync(path, null))
        using (var control = await ordinary.PostAsync(path, null))
        {
            order.Id.ShouldBe(1);
            response.StatusCode.ShouldBe(HttpStatusCode.Created);
            response.Headers.GetValues("X-Order").Single().ShouldBe("test");
            (await response.Content.ReadAsByteArrayAsync()).ShouldBe(await control.Content.ReadAsByteArrayAsync());
            (await response.Content.ReadAsStringAsync()).ShouldBe(await raw.Content.ReadAsStringAsync());
            raw.Content.ReadAsStream().Position.ShouldBe(control.Content.ReadAsStream().Position);
            (await response.Content.ReadAsStreamAsync()).Position.ShouldBe(0);
        }

        var conversion = await app.Client.POSTAsync<Admin.Login.Endpoint_V1, Admin.Login.Request, int>(new());
        conversion.ErrorContent.ShouldNotBeNull();
        conversion.Response.Dispose();
        ordinary.DefaultRequestHeaders.Add("bad", "true");
        var (uncheckedResponse, tolerated) = await ordinary.POSTAsync<Admin.Login.Endpoint_V1, Admin.Login.Request, Order>(new());
        using (uncheckedResponse)
        {
            uncheckedResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
            tolerated.Id.ShouldBe(1);
        }

        app.Client.DefaultRequestHeaders.Add("bad", "true");
        try
        {
            var error = await Fails(() => app.Client.POSTAsync<Admin.Login.Endpoint_V1, Admin.Login.Request, Order>(new()), SchemaViolation);
            error.Violations.Single().ShouldBe(new("/id", "type", "expected integer, received string"));
            await Fails(() => app.Client.POSTAsync<Admin.Login.Endpoint_V1, Admin.Login.Request, EmptyResponse>(new()), SchemaViolation);
            await Fails(() => app.Client.PostAsync(path, null), SchemaViolation);
        }
        finally
        {
            app.Client.DefaultRequestHeaders.Remove("bad");
        }

        app.Calls.ShouldBe(before + 8);
    }

    [Fact]
    public async Task independent_clients_share_only_the_contract_and_check_the_final_method()
    {
        var fetches = app.Fetches;
        app.Document = Orders;
        var contract = await app.LoadResponseContractAsync();
        var configured = 0;
        using var follow = app.CreateClient(c => c.Timeout = TimeSpan.FromSeconds(5), contract.CreateClientOptions());
        using (var direct = app.CreateClient(contract.CreateClientOptions(o =>
               {
                   configured++;
                   o.AllowAutoRedirect = false;
               })))
        {
            using var redirect = await direct.PostAsync("/redirect", null);
            redirect.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            await Fails(() => direct.GetAsync("/missing"), UnmatchedOperation);
        }

        using var final = await follow.PostAsync("/redirect", null);
        final.RequestMessage!.Method.ShouldBe(HttpMethod.Get);
        (await final.Content.ReadAsStringAsync()).ShouldBe("true");
        await Fails(() => follow.GetAsync("/missing"), UnmatchedOperation);
        configured.ShouldBe(1);
        app.Fetches.ShouldBe(fetches + 1);
        await Fails(() => app.EnableResponseContractValidationAsync().AsTask(), Setup);
        await Fails(() => new Host().LoadResponseContractAsync().AsTask(), Setup);
    }

    [Theory]
    [InlineData("https://example.org")]
    [InlineData("//example.org")]
    [InlineData("/\\example.org")]
    [InlineData("/doc#fragment")]
    public async Task rejects_unsafe_paths_before_sending(string path)
    {
        var before = app.Calls;
        await Fails(() => app.LoadResponseContractAsync(path).AsTask(), Setup);
        app.Calls.ShouldBe(before);
    }

    [Theory]
    [InlineData("not json", Setup)]
    [InlineData("""{"openapi":"3.0.3","paths":{}}""", UnsupportedContract)]
    [InlineData("""{"openapi":"3.2.0","jsonSchemaDialect":"urn:unknown","paths":{}}""", UnsupportedContract)]
    [InlineData("""{"openapi":"3.2.0","paths":{},"paths":{}}""", Setup)]
    [InlineData("""{"openapi":"3.2.0","paths":{"/a":{},"/A/":{}}}""", Setup)]
    public async Task rejects_invalid_documents(string document, ResponseContractFailure failure)
    {
        app.Document = document;
        await Fails(() => app.LoadResponseContractAsync().AsTask(), failure);
    }

    static async Task<ResponseContractException> Fails(Func<Task> send, ResponseContractFailure expected)
    {
        var error = await Should.ThrowAsync<ResponseContractException>(send);
        error.Failure.ShouldBe(expected, error.Message);

        return error;
    }

    sealed class Reply(Func<HttpRequestMessage, HttpResponseMessage> create) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = create(request);
            response.RequestMessage ??= request;

            return Task.FromResult(response);
        }
    }

    static HttpResponseMessage Json(string text, int code = 200, string media = "application/json")
        => new((HttpStatusCode)code) { Content = new StringContent(text, Encoding.UTF8, media) };

    async Task<HttpClient> Client(string document, Func<HttpRequestMessage, HttpResponseMessage> create, string pathBase = "/", int limit = 1024)
    {
        app.Document = document;
        var contract = await app.LoadResponseContractAsync(pathBase: pathBase, maxResponseBytes: limit);

        return app.CreateClient(contract.CreateClientOptions(o => o.AddHandlers(new Reply(create))));
    }

    static string Document(string schema, string orderSchema = "{}")
        => """
            {"openapi":"3.2.0","components":{"schemas":{"Order":ORDER}},
             "paths":{"/":{"get":{"responses":{"200":{"content":{"application/json":{"schema":SCHEMA}}}}}}}}
            """.Replace("ORDER", orderSchema).Replace("SCHEMA", schema);
}