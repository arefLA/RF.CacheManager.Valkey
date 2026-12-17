using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using RF.CacheManager.Valkey.Extensions;
using RF.CacheManager.Valkey.Interfaces;
using RF.CacheManager.Valkey.Services;
using RF.CacheManager.Valkey.Tests.Fakers;
using Xunit;
using Valkey.Glide;

namespace RF.CacheManager.Valkey.Tests;

public class SetupTests
{
    private const string Connection = "localhost:6379";

    [Fact]
    public async Task Default_ResolvesValkeyCacheManager()
    {
        var services = new ServiceCollection().AddValkeyCacheManager(Connection);
        await using var provider = services.BuildServiceProvider();

        using var scope = provider.CreateScope();
        Assert.IsType<ValkeyCacheManager<Person>>(scope.ServiceProvider.GetRequiredService<IValkeyCacheManager<Person>>());
    }

    [Fact]
    public async Task ConfigurationOptionsOverload_Registers()
    {
        var services = new ServiceCollection().AddValkeyCacheManager(ConfigurationOptions.Parse(Connection));
        await using var provider = services.BuildServiceProvider();

        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IValkeyCacheManager<Person>>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankConnectionString_Throws(string? connectionString)
    {
        Assert.ThrowsAny<ArgumentException>(() => new ServiceCollection().AddValkeyCacheManager(connectionString));
    }

    [Fact]
    public void UnsupportedKeyword_ThrowsArgumentExceptionNamingIt()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            new ServiceCollection().AddValkeyCacheManager("localhost:6379,abortConnect=false"));

        Assert.Contains("abortConnect", exception.Message);
        Assert.Equal("connectionString", exception.ParamName);
    }

    [Fact]
    public void SupportedKeywords_Parse()
    {
        var services = new ServiceCollection()
            .AddValkeyCacheManager("localhost:6379,ssl=false,user=u,password=p,defaultDatabase=1,connectTimeout=3000,name=app");

        Assert.NotEmpty(services);
    }

    [Fact]
    public void BasicKeywords_AreParsedToTheirValues()
    {
        const string connectionString = "localhost:6379,ssl=true,user=u,password=p,defaultDatabase=1,connectTimeout=3000,name=app";
        var options = ConfigurationOptions.Parse(connectionString);

        Assert.NotEmpty(new ServiceCollection().AddValkeyCacheManager(connectionString));
        Assert.True(options.Ssl);
        Assert.Equal("u", options.User);
        Assert.Equal("p", options.Password);
        Assert.Equal(1, options.DefaultDatabase);
        Assert.Equal(3000, options.ConnectTimeout);
        Assert.Equal("app", options.ClientName);
    }

    // The registration parses with Glide's own parser, so check what that parser makes of each keyword. Not-empty alone passes even if a keyword is ignored.
    [Fact]
    public void ResponseTimeoutKeyword_IsParsed_AndAccepted()
    {
        const string connectionString = "localhost:6379,responseTimeout=3000";

        Assert.Equal(3000, ConfigurationOptions.Parse(connectionString).ResponseTimeout);
        Assert.NotEmpty(new ServiceCollection().AddValkeyCacheManager(connectionString));
    }

    [Fact]
    public void ReadFromKeyword_IsParsed_AndAccepted()
    {
        const string connectionString = "localhost:6379,readFrom=PreferReplica";

        Assert.Equal(global::Valkey.Glide.ConnectionConfiguration.ReadFromStrategy.PreferReplica, ConfigurationOptions.Parse(connectionString).ReadFrom!.Value.Strategy);
        Assert.NotEmpty(new ServiceCollection().AddValkeyCacheManager(connectionString));
    }

    [Fact]
    public void ProtocolKeyword_IsParsed_AndAccepted()
    {
        const string connectionString = "localhost:6379,protocol=Resp3";

        Assert.Equal(Protocol.Resp3, ConfigurationOptions.Parse(connectionString).Protocol);
        Assert.NotEmpty(new ServiceCollection().AddValkeyCacheManager(connectionString));
    }

    [Fact]
    public async Task Decorator_IsRegisteredAndWrapsDefault()
    {
        var store = new FakeEntryStore();
        var services = new ServiceCollection()
            .AddValkeyCacheManager(Connection, o => o.CustomImplementation = typeof(FakeCustomCacheManager<>));
        services.AddSingleton<IValkeyEntryStore>(store); // replaces the real store: no server needed

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var cache = scope.ServiceProvider.GetRequiredService<IValkeyCacheManager<Person>>();

        Assert.IsType<FakeCustomCacheManager<Person>>(cache);
        var before = FakeCustomCacheManager<Person>.Calls;
        await cache.SetAsync("k", new Person { Id = 1 });
        var read = await cache.GetAsync("k");

        Assert.Equal(1, read?.Id);
        Assert.Equal(before + 2, FakeCustomCacheManager<Person>.Calls);
        Assert.True(store.Entries.ContainsKey("k"));
    }

    [Fact]
    public async Task OnDeserializationError_IsPassedToTheRegisteredStore_ForAnUnreadableExpiryField()
    {
        var calls = new List<(string Key, Exception Error)>();
        var services = new ServiceCollection()
            .AddValkeyCacheManager(Connection, o => o.OnDeserializationError = (key, error) => calls.Add((key, error)));
        await using var provider = services.BuildServiceProvider();

        var store = Assert.IsType<Internal.ValkeyEntryStore>(provider.GetRequiredService<IValkeyEntryStore>());
        var readable = store.TryReadExpiry("my-key", "abc", "-1", out _, out _);

        Assert.False(readable);
        var call = Assert.Single(calls);
        Assert.Equal("my-key", call.Key);
        Assert.IsType<FormatException>(call.Error);
    }

    // BUG-6 in CacheManager.Redis: a manager for one type was accepted, then broke startup with an unrelated error.
    [Fact]
    public void ClosedType_ThrowsArgumentExceptionNamingTheOption()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            new ServiceCollection().AddValkeyCacheManager(Connection, o => o.CustomImplementation = typeof(ClosedPersonCache)));

        Assert.Equal("CustomImplementation", exception.ParamName);
        Assert.Contains("register it yourself", exception.Message);
    }

    // WEAK-6 in CacheManager.Redis: an invalid type was silently ignored.
    [Theory]
    [InlineData(typeof(List<>))]                     // does not implement the interface
    [InlineData(typeof(string))]                     // not generic
    [InlineData(typeof(Dictionary<,>))]              // two type parameters
    [InlineData(typeof(IValkeyCacheManager<>))]      // an interface
    [InlineData(typeof(AbstractCache<>))]            // abstract
    [InlineData(typeof(WrongArgumentCache<>))]       // implements the interface for Person, not for T
    public void InvalidCustomImplementation_Throws(Type type)
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            new ServiceCollection().AddValkeyCacheManager(Connection, o => o.CustomImplementation = type));

        Assert.Equal("CustomImplementation", exception.ParamName);
    }

    [Fact]
    public void ClosedRegistrationAfterTheCall_ReplacesTheDefaultForThatTypeOnly()
    {
        var services = new ServiceCollection().AddValkeyCacheManager(Connection);
        services.AddScoped<IValkeyCacheManager<Person>, ClosedPersonCache>();
        services.AddSingleton<IValkeyEntryStore>(new FakeEntryStore());

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<ClosedPersonCache>(scope.ServiceProvider.GetRequiredService<IValkeyCacheManager<Person>>());
        Assert.IsType<ValkeyCacheManager<Animal>>(scope.ServiceProvider.GetRequiredService<IValkeyCacheManager<Animal>>());
    }

    [Fact]
    public async Task InstanceName_IsPartOfTheStoredKey()
    {
        var services = new ServiceCollection().AddValkeyCacheManager(Connection, o => o.InstanceName = "app:");
        await using var provider = services.BuildServiceProvider();

        var store = Assert.IsType<Internal.ValkeyEntryStore>(provider.GetRequiredService<IValkeyEntryStore>());

        Assert.Equal("app:user:1", store.KeyFor("user:1"));
    }

    [Fact]
    public async Task NoLoggerRegistered_StillResolves()
    {
        var services = new ServiceCollection().AddValkeyCacheManager(Connection); // no AddLogging()
        await using var provider = services.BuildServiceProvider();

        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IValkeyCacheManager<Person>>());
    }

    [Fact]
    public async Task Manager_CanBeInjectedIntoASingleton_WithScopeValidation()
    {
        var services = new ServiceCollection().AddValkeyCacheManager(Connection);
        services.AddSingleton<IValkeyEntryStore>(new FakeEntryStore());
        services.AddSingleton<PersonCacheHolder>();
        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        Assert.NotNull(provider.GetRequiredService<PersonCacheHolder>().Cache);
    }

    [Fact]
    public async Task Manager_WithCustomImplementation_StillResolvesInsideAScope_AndCanTakeScopedServices()
    {
        var services = new ServiceCollection()
            .AddValkeyCacheManager(Connection, o => o.CustomImplementation = typeof(ScopedNeedingCache<>));
        services.AddSingleton<IValkeyEntryStore>(new FakeEntryStore());
        services.AddScoped<ScopedDependency>();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        using var scope = provider.CreateScope();

        Assert.IsType<ScopedNeedingCache<Person>>(scope.ServiceProvider.GetRequiredService<IValkeyCacheManager<Person>>());
    }

    [Fact]
    public void AddValkeyCacheManager_CalledTwice_Throws()
    {
        var services = new ServiceCollection().AddValkeyCacheManager(Connection);

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddValkeyCacheManager(Connection));
        Assert.Contains("one call", exception.Message);
        Assert.Throws<InvalidOperationException>(
            () => services.AddValkeyCacheManager(ConfigurationOptions.Parse(Connection)));
    }

    [Fact]
    public void AddValkeyCacheManager_CalledTwice_LeavesTheFirstRegistrationsUntouched()
    {
        var services = new ServiceCollection().AddValkeyCacheManager(Connection);
        var count = services.Count;

        Assert.Throws<InvalidOperationException>(() => services.AddValkeyCacheManager(Connection));

        Assert.Equal(count, services.Count);
    }

    [Fact]
    public void Manager_Registrations_AreTransient()
    {
        var services = new ServiceCollection().AddValkeyCacheManager(Connection);

        Assert.Equal(ServiceLifetime.Transient, services.Single(d => d.ServiceType == typeof(IValkeyCacheManager<>)).Lifetime);
        Assert.Equal(ServiceLifetime.Transient, services.Single(d => d.ServiceType == typeof(ValkeyCacheManager<>)).Lifetime);
    }

    [Fact]
    public void Manager_CustomImplementation_IsTransient()
    {
        var services = new ServiceCollection()
            .AddValkeyCacheManager(Connection, o => o.CustomImplementation = typeof(FakeCustomCacheManager<>));

        Assert.Equal(ServiceLifetime.Transient, services.Single(d => d.ServiceType == typeof(IValkeyCacheManager<>)).Lifetime);
    }

    [Fact]
    public async Task Manager_StoreAndOptions_AreStillShared()
    {
        var services = new ServiceCollection().AddValkeyCacheManager(Connection);
        await using var provider = services.BuildServiceProvider();

        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        Assert.Same(first.ServiceProvider.GetRequiredService<IValkeyEntryStore>(),
            second.ServiceProvider.GetRequiredService<IValkeyEntryStore>());
        Assert.Same(first.ServiceProvider.GetRequiredService<ValkeyCacheManagerOptions>(),
            second.ServiceProvider.GetRequiredService<ValkeyCacheManagerOptions>());
    }

    [Fact]
    public void AddValkeyCacheManager_CalledTwice_WithDifferentOptions_Throws()
    {
        var services = new ServiceCollection().AddValkeyCacheManager(Connection);

        Assert.Throws<InvalidOperationException>(() =>
            services.AddValkeyCacheManager(Connection, o => o.InstanceName = "other:"));
    }

    private sealed class PersonCacheHolder(IValkeyCacheManager<Person> cache)
    {
        public IValkeyCacheManager<Person> Cache { get; } = cache;
    }

    private sealed class ScopedDependency;

    private sealed class ScopedNeedingCache<T>(ValkeyCacheManager<T> inner, ScopedDependency dependency)
        : IValkeyCacheManager<T> where T : class
    {
        public ScopedDependency Dependency { get; } = dependency;
        public Task<T?> GetAsync(string key, CancellationToken cancellationToken = default) => inner.GetAsync(key, cancellationToken);
        public Task<TResult> GetOrSetAsync<TResult>(string key, Func<CancellationToken, Task<TResult>> factory,
            Microsoft.Extensions.Caching.Distributed.DistributedCacheEntryOptions? options = null,
            CancellationToken cancellationToken = default) where TResult : T?
            => inner.GetOrSetAsync(key, factory, options, cancellationToken);
        public Task SetAsync(string key, T entity, CancellationToken cancellationToken = default) => inner.SetAsync(key, entity, cancellationToken);
        public Task SetAsync(string key, T entity, Microsoft.Extensions.Caching.Distributed.DistributedCacheEntryOptions options,
            CancellationToken cancellationToken = default) => inner.SetAsync(key, entity, options, cancellationToken);
        public Task RefreshAsync(string key, CancellationToken cancellationToken = default) => inner.RefreshAsync(key, cancellationToken);
        public Task<bool> TryRefreshAsync(string key, CancellationToken cancellationToken = default) => inner.TryRefreshAsync(key, cancellationToken);
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => inner.RemoveAsync(key, cancellationToken);
        public Task<bool> TryRemoveAsync(string key, CancellationToken cancellationToken = default) => inner.TryRemoveAsync(key, cancellationToken);
    }
}
