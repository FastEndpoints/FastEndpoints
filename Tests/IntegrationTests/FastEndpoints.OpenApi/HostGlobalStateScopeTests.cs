using System.Text.Json;
using FakeItEasy;
using FastEndpoints;
using FluentValidation;

namespace OpenApi;

[Collection(PolymorphicOneOfCollection.Name)]
public class HostGlobalStateScopeTests
{
    [Fact]
    public void globals_are_restored_when_the_protected_lifetime_throws()
    {
        var previousResolver = MainExtensions.HostServiceResolver;
        var previousSerializerConfigured = MainExtensions.SerializerConfigured;
        var previousSerializerOptions = Config.SerOpts.Options;
        var previousNameResolver = ValidatorOptions.Global.PropertyNameResolver;
        var replacementResolver = A.Fake<IServiceResolver>();
        var replacementSerializerOptions = new JsonSerializerOptions();

        Should.Throw<InvalidOperationException>(() =>
        {
            using var globalState = new HostGlobalStateScope();
            MainExtensions.HostServiceResolver = replacementResolver;
            MainExtensions.SerializerConfigured = !previousSerializerConfigured;
            Config.SerOpts.Options = replacementSerializerOptions;
            ValidatorOptions.Global.PropertyNameResolver = (_, _, _) => "replacement";

            throw new InvalidOperationException("Protected lifetime failed.");
        });

        MainExtensions.HostServiceResolver.ShouldBeSameAs(previousResolver);
        MainExtensions.SerializerConfigured.ShouldBe(previousSerializerConfigured);
        Config.SerOpts.Options.ShouldBeSameAs(previousSerializerOptions);
        ValidatorOptions.Global.PropertyNameResolver.ShouldBeSameAs(previousNameResolver);
    }

    [Fact]
    public void request_host_restores_globals_and_endpoint_settings_when_the_protected_lifetime_throws()
    {
        using var original = new EndpointSettingsScope();
        var previousSerializerConfigured = MainExtensions.SerializerConfigured;
        Func<EndpointDefinition, bool> filter = _ => true;
        Action<EndpointDefinition> configurator = _ => { };
        var settings = Config.EpOpts;
        settings.RoutePrefix = "api";
        settings.Filter = filter;
        settings.Configurator = configurator;

        Should.Throw<InvalidOperationException>(() =>
        {
            using var scope = new RequestHostScope();
            MainExtensions.SerializerConfigured = !previousSerializerConfigured;
            settings.RoutePrefix.ShouldBeNull();
            settings.Filter.ShouldBeNull();
            settings.Configurator.ShouldBeNull();

            throw new InvalidOperationException("Protected lifetime failed.");
        });

        MainExtensions.SerializerConfigured.ShouldBe(previousSerializerConfigured);
        settings.RoutePrefix.ShouldBe("api");
        settings.Filter.ShouldBeSameAs(filter);
        settings.Configurator.ShouldBeSameAs(configurator);
    }
}
