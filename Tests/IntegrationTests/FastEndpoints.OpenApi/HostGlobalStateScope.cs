using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using FastEndpoints;
using FastEndpoints.OpenApi;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace OpenApi;

sealed class HostGlobalStateScope : IDisposable
{
    readonly IServiceResolver? _resolver = MainExtensions.HostServiceResolver;
    readonly bool _serializerConfigured = MainExtensions.SerializerConfigured;
    readonly JsonSerializerOptions _serializerOptions = Config.SerOpts.Options;
    readonly Func<Type, MemberInfo, LambdaExpression, string> _nameResolver = ValidatorOptions.Global.PropertyNameResolver;

    public void Dispose()
    {
        Config.SerOpts.Options = _serializerOptions;
        MainExtensions.SerializerConfigured = _serializerConfigured;
        ValidatorOptions.Global.PropertyNameResolver = _nameResolver;
        MainExtensions.HostServiceResolver = _resolver;
    }
}

sealed class EndpointSettingsScope : IDisposable
{
    readonly string? _routePrefix = Config.EpOpts.RoutePrefix;
    readonly Func<EndpointDefinition, bool>? _filter = Config.EpOpts.Filter;
    readonly Action<EndpointDefinition>? _configurator = Config.EpOpts.Configurator;

    public EndpointSettingsScope()
    {
        Config.EpOpts.RoutePrefix = null;
        Config.EpOpts.Filter = null;
        Config.EpOpts.Configurator = null;
    }

    public void Dispose()
    {
        Config.EpOpts.RoutePrefix = _routePrefix;
        Config.EpOpts.Filter = _filter;
        Config.EpOpts.Configurator = _configurator;
    }
}

sealed class RequestHostScope : IDisposable
{
    readonly EndpointSettingsScope _endpointSettings = new();
    readonly HostGlobalStateScope _globalState = new();

    public void Dispose()
    {
        try
        {
            _globalState.Dispose();
        }
        finally
        {
            _endpointSettings.Dispose();
        }
    }
}

static class RequestHost
{
    internal static WebApplication Build(Func<Type, bool> filter, Action<DocumentOptions>? configure = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddFastEndpoints(o =>
        {
            o.DisableAutoDiscovery = true;
            o.Assemblies = [typeof(RequestHost).Assembly];
            o.Filter = filter;
        });
        builder.Services.OpenApiDocument(configure);

        return builder.Build();
    }

    internal static async Task<HttpClient> StartAsync(WebApplication app)
    {
        app.UseFastEndpoints();
        app.MapOpenApi();
        await app.StartAsync();

        return app.GetTestClient();
    }

    internal static async IAsyncEnumerable<JsonNode> FetchDocumentTwiceAsync(HttpClient client)
    {
        for (var i = 0; i < 2; i++)
            yield return JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json"))!;
    }
}
