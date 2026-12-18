using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using RF.CacheManager.Valkey.Extensions;
using RF.CacheManager.Valkey.Interfaces;
using RF.CacheManager.Valkey.Tests.Fakers;
using Xunit;

namespace RF.CacheManager.Valkey.Tests.Integration;

/// <summary>The whole stack: AddValkeyCacheManager, the typed manager, a real server.</summary>
public class ValkeyCacheManagerIntegrationTests : IAsyncLifetime
{
    private ServiceProvider? _provider;

    public Task InitializeAsync()
    {
        var url = IntegrationFactAttribute.Url ?? "localhost:6379";
        _provider = new ServiceCollection()
            .AddValkeyCacheManager(url, o => o.InstanceName = $"test:{Guid.NewGuid():N}:")
            .BuildServiceProvider();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_provider is not null) await _provider.DisposeAsync();
    }

    private IValkeyCacheManager<T> Cache<T>() where T : class
        => _provider!.CreateScope().ServiceProvider.GetRequiredService<IValkeyCacheManager<T>>();

    [IntegrationFact]
    public async Task SetGetRemove_AgainstARealServer()
    {
        var cache = Cache<Person>();

        await cache.SetAsync("u1", new Person { Id = 1, Name = "Ada" });
        Assert.Equal("Ada", (await cache.GetAsync("u1"))?.Name);

        Assert.True(await cache.RemoveAsync("u1"));
        Assert.False(await cache.RemoveAsync("u1"));
        Assert.Null(await cache.GetAsync("u1"));
    }

    [IntegrationFact]
    public async Task Remove_OfATaggedEntry_ReturnsTrue_AndRefreshOfAMissingOneFalse()
    {
        var cache = Cache<Person>();

        await cache.SetAsync("t1", new Person { Id = 1 }, ["group"]);

        Assert.True(await cache.RefreshAsync("t1"));
        Assert.True(await cache.RemoveAsync("t1"));
        Assert.False(await cache.RefreshAsync("t1"));
        Assert.False(await cache.RemoveAsync("t1"));
    }

    [IntegrationFact]
    public async Task ReservedAndBlankKeys_Throw_AgainstARealServer()
    {
        var cache = Cache<Person>();
        var reserved = "__rf_tag__:x";

        await Assert.ThrowsAsync<ArgumentException>(() => cache.GetAsync(reserved));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.GetAsync(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.RemoveAsync(reserved));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.RefreshAsync(" "));
    }

    [IntegrationFact]
    public async Task GetOrSet_StoresWithOptions_AndReusesTheValue()
    {
        var cache = Cache<Person>();
        var calls = 0;
        var options = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(1) };

        for (var i = 0; i < 3; i++)
            await cache.GetOrSetAsync("u2", _ => { calls++; return Task.FromResult(new Person { Id = 2 }); }, options);

        Assert.Equal(1, calls);
        Assert.True(await cache.RefreshAsync("u2"));
    }
}
