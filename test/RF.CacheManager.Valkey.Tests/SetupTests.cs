using System;
using System.Collections.Generic;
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
}
