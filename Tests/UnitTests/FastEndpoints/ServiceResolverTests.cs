using FakeItEasy;
using FastEndpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ServiceResolverTests;

public class ServiceResolverTests
{
    static IHttpContextAccessor RequestContext(IServiceProvider provider)
    {
        var accessor = A.Fake<IHttpContextAccessor>();
        A.CallTo(() => accessor.HttpContext).Returns(new DefaultHttpContext { RequestServices = provider });

        return accessor;
    }

    [Fact]
    public void CreateInstance_CreatesInstanceOfType()
    {
        var services = new ServiceCollection();
        using var provider = services.BuildServiceProvider();
        var resolver = new ServiceResolver(provider);

        var instance = resolver.CreateInstance(typeof(TestService));

        instance.ShouldNotBeNull();
        instance.ShouldBeOfType<TestService>();
    }

    [Fact]
    public void CreateInstance_UsesProvidedServiceProvider()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDependency, TestDependency>();
        using var provider = services.BuildServiceProvider();
        using var root = new ServiceCollection().BuildServiceProvider();
        var resolver = new ServiceResolver(root);

        var instance = resolver.CreateInstance(typeof(ServiceWithDependency), provider);

        instance.ShouldNotBeNull();
        instance.ShouldBeOfType<ServiceWithDependency>();
    }

    [Fact]
    public void CreateInstance_UsesHttpContextRequestServicesIfAvailable()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDependency, TestDependency>();
        using var provider = services.BuildServiceProvider();

        var ctxAccessor = RequestContext(provider);

        using var root = new ServiceCollection().BuildServiceProvider();
        var resolver = new ServiceResolver(root, ctxAccessor);

        var instance = resolver.CreateInstance(typeof(ServiceWithDependency));

        instance.ShouldNotBeNull();
        instance.ShouldBeOfType<ServiceWithDependency>();
    }

    [Fact]
    public void CreateInstance_CachesDelegateForRepeatedCalls()
    {
        var services = new ServiceCollection();
        using var provider = services.BuildServiceProvider();
        var resolver = new ServiceResolver(provider);

        var instance1 = resolver.CreateInstance(typeof(TestService));
        var instance2 = resolver.CreateInstance(typeof(TestService));

        // Both should succeed and be different instances (not singletons)
        instance1.ShouldNotBeNull();
        instance2.ShouldNotBeNull();
        instance1.ShouldNotBeSameAs(instance2);
    }

    [Fact]
    public void CreateSingleton_CreatesSingletonInstance()
    {
        var services = new ServiceCollection();
        using var provider = services.BuildServiceProvider();
        var resolver = new ServiceResolver(provider);

        var instance1 = resolver.CreateSingleton(typeof(TestService));
        var instance2 = resolver.CreateSingleton(typeof(TestService));

        instance1.ShouldNotBeNull();
        instance2.ShouldNotBeNull();
        instance1.ShouldBeSameAs(instance2);
    }

    [Fact]
    public void CreateSingleton_WithActiveRequestScope_DoesNotResolveScopedDependenciesFromRequestScope()
    {
        // a cached singleton must not capture the scoped services of whichever request happened to create it first.
        var services = new ServiceCollection();
        services.AddScoped<IDependency, TestDependency>();
        using var rootProvider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var requestScope = rootProvider.CreateScope();

        var ctxAccessor = RequestContext(requestScope.ServiceProvider);

        var resolver = new ServiceResolver(rootProvider, ctxAccessor);

        var create = () => resolver.CreateSingleton(typeof(ServiceWithDependency));

        create.ShouldThrow<InvalidOperationException>().Message.ShouldContain("root provider");
    }

    [Fact]
    public void CreateSingleton_WithActiveRequestScope_UsesRootProviderOfTheRequestHost()
    {
        // simulates a torn-down host whose resolver still lingers in the static ServiceResolver.Instance while
        // another host serves the request. the singleton must be built from the live host's root provider.
        var staleRootProvider = new ServiceCollection().BuildServiceProvider();
        staleRootProvider.Dispose();

        var liveServices = new ServiceCollection();
        liveServices.AddSingleton<IDependency, TestDependency>();
        liveServices.AddSingleton<IServiceResolver, ServiceResolver>();
        using var liveRootProvider = liveServices.BuildServiceProvider();
        using var requestScope = liveRootProvider.CreateScope();

        var ctxAccessor = RequestContext(requestScope.ServiceProvider);

        var resolver = new ServiceResolver(staleRootProvider, ctxAccessor);

        var instance = resolver.CreateSingleton(typeof(ServiceWithDependency));

        instance.ShouldBeOfType<ServiceWithDependency>();
    }

    [Fact]
    public void CreateSingleton_WithActiveRequestScope_DoesNotResolveScopedDependenciesFromRequestHostScope()
    {
        var staleRootProvider = new ServiceCollection().BuildServiceProvider();
        staleRootProvider.Dispose();

        var liveServices = new ServiceCollection();
        liveServices.AddScoped<IDependency, TestDependency>();
        liveServices.AddSingleton<IServiceResolver, ServiceResolver>();
        using var liveRootProvider = liveServices.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var requestScope = liveRootProvider.CreateScope();

        var ctxAccessor = RequestContext(requestScope.ServiceProvider);

        var resolver = new ServiceResolver(staleRootProvider, ctxAccessor);

        var create = () => resolver.CreateSingleton(typeof(ServiceWithDependency));

        create.ShouldThrow<InvalidOperationException>().Message.ShouldContain("root provider");
    }

    [Fact]
    public void CreateSingleton_InUnitTestMode_UsesHttpContextRequestServices()
    {
        // unit test mode registers test services only on the http context, the captured root provider is empty.
        var services = new ServiceCollection();
        services.AddSingleton<IDependency, TestDependency>();
        using var provider = services.BuildServiceProvider();

        var ctxAccessor = RequestContext(provider);

        using var root = new ServiceCollection().BuildServiceProvider();
        var resolver = new ServiceResolver(root, ctxAccessor, isUnitTestMode: true);

        var instance = resolver.CreateSingleton(typeof(ServiceWithDependency));

        instance.ShouldBeOfType<ServiceWithDependency>();
    }

    [Fact]
    public void CreateScope_InNormalMode_ReturnsScope()
    {
        var services = new ServiceCollection();
        using var provider = services.BuildServiceProvider();
        var resolver = new ServiceResolver(provider);

        using var scope = resolver.CreateScope();

        scope.ShouldNotBeNull();
        scope.ServiceProvider.ShouldNotBeNull();
    }

    [Fact]
    public void CreateScope_InUnitTestMode_WithHttpContext_ReturnsScope()
    {
        var services = new ServiceCollection();
        using var provider = services.BuildServiceProvider();

        var ctxAccessor = RequestContext(provider);

        var resolver = new ServiceResolver(provider, ctxAccessor, isUnitTestMode: true);

        using var scope = resolver.CreateScope();

        scope.ShouldNotBeNull();
    }

    [Fact]
    public void CreateScope_InUnitTestMode_WithoutHttpContext_ThrowsInvalidOperationException()
    {
        var services = new ServiceCollection();
        using var provider = services.BuildServiceProvider();

        var ctxAccessor = A.Fake<IHttpContextAccessor>();
        A.CallTo(() => ctxAccessor.HttpContext).Returns(null);

        var resolver = new ServiceResolver(provider, ctxAccessor, isUnitTestMode: true);

        var ex = Assert.Throws<InvalidOperationException>(() => resolver.CreateScope());
        ex.Message.ShouldContain("unit test environment");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resolve_And_TryResolve_Use_Registered_Services(bool inRequest)
    {
        var service = new TestServiceImpl();
        var keyed = new TestServiceImpl();
        using var provider = new ServiceCollection()
                             .AddSingleton<ITestService>(service)
                             .AddKeyedSingleton<ITestService>("myKey", keyed)
                             .BuildServiceProvider();
        using var emptyRoot = new ServiceCollection().BuildServiceProvider();
        var resolver = inRequest ? new ServiceResolver(emptyRoot, RequestContext(provider)) : new ServiceResolver(provider);

        resolver.Resolve<ITestService>().ShouldBeSameAs(service);
        resolver.Resolve(typeof(ITestService)).ShouldBeSameAs(service);
        resolver.TryResolve<ITestService>().ShouldBeSameAs(service);
        resolver.TryResolve(typeof(ITestService)).ShouldBeSameAs(service);

        resolver.Resolve<ITestService>("myKey").ShouldBeSameAs(keyed);
        resolver.Resolve(typeof(ITestService), "myKey").ShouldBeSameAs(keyed);
        resolver.TryResolve<ITestService>("myKey").ShouldBeSameAs(keyed);
        resolver.TryResolve(typeof(ITestService), "myKey").ShouldBeSameAs(keyed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TryResolve_Missing_Service_Returns_Null_Without_Falling_Back_To_Disposed_Root(bool inRequest)
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var staleRoot = new ServiceCollection().BuildServiceProvider();
        staleRoot.Dispose();

        var resolver = inRequest ? new ServiceResolver(staleRoot, RequestContext(provider)) : new ServiceResolver(provider);

        resolver.TryResolve<ITestService>().ShouldBeNull();
        resolver.TryResolve(typeof(ITestService)).ShouldBeNull();
        resolver.TryResolve<ITestService>("myKey").ShouldBeNull();
        resolver.TryResolve(typeof(ITestService), "myKey").ShouldBeNull();
    }
}

// Test helper types
file interface ITestService;

file class TestServiceImpl : ITestService;

file class TestService;

file interface IDependency;

file class TestDependency : IDependency;

file class ServiceWithDependency(IDependency dependency)
{
    public IDependency Dependency { get; } = dependency;
}