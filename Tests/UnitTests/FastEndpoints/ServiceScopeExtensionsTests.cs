using FastEndpoints;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ServiceScopeExtensionsTests;

public class ServiceScopeExtensionsTests
{
    [Fact]
    public void Resolve_And_TryResolve_Return_The_Scoped_Instance_For_Each_Registration()
    {
        using var provider = new ServiceCollection()
                             .AddScoped<IScopedService, ScopedServiceImpl>()
                             .AddKeyedScoped<IScopedService, ScopedServiceImpl>("myKey")
                             .BuildServiceProvider();
        using var scope = provider.CreateScope();
        var service = scope.Resolve<IScopedService>();
        var keyed = scope.Resolve<IScopedService>("myKey");

        service.ShouldBeOfType<ScopedServiceImpl>();
        keyed.ShouldBeOfType<ScopedServiceImpl>();
        keyed.ShouldNotBeSameAs(service);

        scope.Resolve<IScopedService>().ShouldBeSameAs(service);
        scope.Resolve(typeof(IScopedService)).ShouldBeSameAs(service);
        scope.TryResolve<IScopedService>().ShouldBeSameAs(service);
        scope.TryResolve(typeof(IScopedService)).ShouldBeSameAs(service);

        scope.Resolve(typeof(IScopedService), "myKey").ShouldBeSameAs(keyed);
        scope.TryResolve<IScopedService>("myKey").ShouldBeSameAs(keyed);
        scope.TryResolve(typeof(IScopedService), "myKey").ShouldBeSameAs(keyed);
    }

    [Fact]
    public void TryResolve_Returns_Null_For_Missing_Services()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var scope = provider.CreateScope();

        scope.TryResolve<IScopedService>().ShouldBeNull();
        scope.TryResolve(typeof(IScopedService)).ShouldBeNull();
        scope.TryResolve<IScopedService>("myKey").ShouldBeNull();
        scope.TryResolve(typeof(IScopedService), "myKey").ShouldBeNull();
    }

    [Fact]
    public void Resolve_Throws_For_Missing_Services()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.Throws<InvalidOperationException>(() => scope.Resolve<IScopedService>());
        Assert.Throws<InvalidOperationException>(() => scope.Resolve(typeof(IScopedService)));
        Assert.Throws<InvalidOperationException>(() => scope.Resolve<IScopedService>("myKey"));
        Assert.Throws<InvalidOperationException>(() => scope.Resolve(typeof(IScopedService), "myKey"));
    }

    [Fact]
    public void ScopedService_ReturnsDifferentInstancesAcrossScopes()
    {
        var services = new ServiceCollection();
        services.AddScoped<IScopedService, ScopedServiceImpl>();
        using var provider = services.BuildServiceProvider();

        IScopedService service1;
        IScopedService service2;

        using (var scope1 = provider.CreateScope())
            service1 = scope1.Resolve<IScopedService>();

        using (var scope2 = provider.CreateScope())
            service2 = scope2.Resolve<IScopedService>();

        service1.ShouldNotBeSameAs(service2);
    }
}

// Test helper types
file interface IScopedService;

file class ScopedServiceImpl : IScopedService;