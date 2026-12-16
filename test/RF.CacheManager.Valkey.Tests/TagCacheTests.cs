using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using RF.CacheManager.Valkey.Extensions;
using RF.CacheManager.Valkey.Interfaces;
using RF.CacheManager.Valkey.Internal;
using RF.CacheManager.Valkey.Services;
using RF.CacheManager.Valkey.Tests.Fakers;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

public class TagCacheTests
{
    private readonly FakeEntryStore _store = new();
    private readonly ValkeyCacheManagerOptions _options = new();

    private ValkeyCacheManager<T> Cache<T>() where T : class => new(_store, _options);

    [Fact]
    public async Task TaggedSet_SendsTagsAndValueToTheStore()
    {
        var options = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(1) };

        await Cache<Person>().SetAsync("k", new Person { Id = 1 }, options, ["a", "b"]);

        Assert.Equal(["a", "b"], _store.Tags["k"]);
        Assert.Same(options, _store.LastOptions["k"]);
        Assert.NotNull(await Cache<Person>().GetAsync("k"));
    }

    [Fact]
    public async Task TaggedSet_NullOptions_UseTheDefaults()
    {
        _options.DefaultCacheOptions = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) };

        await Cache<Person>().SetAsync("k", new Person(), null, ["a"]);

        Assert.Same(_options.DefaultCacheOptions, _store.LastOptions["k"]);
    }

    [Fact]
    public async Task TaggedSet_BadInput_ThrowsBeforeTheStoreIsCalled()
    {
        var cache = Cache<Person>();

        await Assert.ThrowsAsync<ArgumentException>(() => cache.SetAsync(" ", new Person(), null, ["a"]));
        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.SetAsync("k", null!, null, ["a"]));
        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.SetAsync("k", new Person(), null, null!));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.SetAsync("k", new Person(), null, [""]));
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task TaggedSet_StillRunsTheSubclassDataLossCheck()
    {
        _options.ThrowOnSubclassDataLoss = true;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Cache<Animal>().SetAsync("k", new Dog(), null, ["a"]));
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task Evict_RemovesEntriesOfAnyType()
    {
        await Cache<Person>().SetAsync("p", new Person(), null, ["user:1"]);
        await Cache<Animal>().SetAsync("a", new Animal(), null, ["user:1"]);
        await Cache<Animal>().SetAsync("other", new Animal(), null, ["user:2"]);

        var removed = await Cache<Person>().EvictByTagAsync("user:1");

        Assert.Equal(2, removed);
        Assert.Equal(["other"], _store.Entries.Keys);
    }

    [Fact]
    public async Task Resolves_FromDependencyInjection_AsTheDefaultManager()
    {
        await using var provider = new ServiceCollection().AddValkeyCacheManager("localhost:6379").BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<ValkeyCacheManager<Person>>(scope.ServiceProvider.GetRequiredService<IValkeyTagCache<Person>>());
    }

    // The reserved-key checks run before any connection is made, so a connection that must never connect proves it.
    private static ValkeyEntryStore OfflineStore()
        => new(new ValkeyConnection(() => throw new InvalidOperationException("must not connect")), "app:");

    [Fact]
    public async Task ReservedKey_ThrowsOnSetRemoveRefresh_AndMissesOnGet()
    {
        var store = OfflineStore();
        var key = TagKeys.ReservedPrefix + "user:1";

        await Assert.ThrowsAsync<ArgumentException>(() => store.SetAsync(key, [1], null));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SetAsync(key, [1], null, ["a"]));
        await Assert.ThrowsAsync<ArgumentException>(() => store.RemoveAsync(key));
        await Assert.ThrowsAsync<ArgumentException>(() => store.RefreshAsync(key));
        Assert.Null(await store.GetAsync(key));
    }

    [Fact]
    public async Task ReservedKey_TryMethodsReturnFalse_WithoutThrowing()
    {
        var cache = new ValkeyCacheManager<Person>(OfflineStore(), _options);
        var key = TagKeys.ReservedPrefix + "x";

        Assert.False(await cache.TryRefreshAsync(key));
        Assert.False(await cache.TryRemoveAsync(key));
        Assert.Null(await cache.GetAsync(key));
    }

    [Fact]
    public async Task BadTags_ThrowBeforeTheStoreConnects()
    {
        var store = OfflineStore();

        await Assert.ThrowsAsync<ArgumentException>(() => store.SetAsync("k", [1], null, [" bad"]));
        await Assert.ThrowsAsync<ArgumentException>(() => store.EvictByTagAsync(""));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.SetAsync("k", [1],
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.Zero }, ["a"]));
    }

    [Fact]
    public async Task TypicalUse_ThroughTheInterface_WithPlainCollections()
    {
        IValkeyTagCache<Person> cache = Cache<Person>();
        var options = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) };

        await cache.SetAsync("p1", new Person { Id = 1, Name = "Ada" }, options, new List<string> { "user:1" });
        await cache.SetAsync("p2", new Person { Id = 2, Name = "Bob" }, options, new HashSet<string> { "user:1", "all" });
        await cache.SetAsync("p3", new Person { Id = 3, Name = "Cy" }, options, new[] { "user:3" });

        Assert.Equal(2, await cache.EvictByTagAsync("user:1"));
        Assert.Equal(["p3"], _store.Entries.Keys);
    }

    [Fact]
    public async Task TaggedSet_EmptyTagList_IsStored()
    {
        await Cache<Person>().SetAsync("k", new Person { Id = 1 }, null, Array.Empty<string>());

        Assert.Empty(_store.Tags["k"]);
        Assert.Contains("k", _store.Entries.Keys);
    }

    [Fact]
    public async Task TaggedSet_MoreThan32Tags_Throws()
    {
        var tags = Enumerable.Range(0, 33).Select(i => $"t{i}").ToList();

        await Assert.ThrowsAsync<ArgumentException>(() => Cache<Person>().SetAsync("k", new Person(), null, tags));
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task TaggedSet_ReservedKey_Throws()
    {
        var cache = new ValkeyCacheManager<Person>(OfflineStore(), _options);

        await Assert.ThrowsAsync<ArgumentException>(
            () => cache.SetAsync(TagKeys.ReservedPrefix + "x", new Person(), null, ["a"]));
    }

    [Fact]
    public async Task GetOrSet_ReservedKey_ThrowsBeforeTheFactoryRuns()
    {
        var cache = new ValkeyCacheManager<Person>(OfflineStore(), _options);
        var factoryRan = false;

        await Assert.ThrowsAsync<ArgumentException>(() => cache.GetOrSetAsync(TagKeys.ReservedPrefix + "x", _ =>
        {
            factoryRan = true;
            return Task.FromResult(new Person());
        }));

        Assert.False(factoryRan);
    }

    [Fact]
    public async Task Evict_NullOrBadTag_Throws()
    {
        var cache = new ValkeyCacheManager<Person>(OfflineStore(), _options);

        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.EvictByTagAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.EvictByTagAsync("  "));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.EvictByTagAsync(new string('a', 257)));
    }

    [Fact]
    public async Task CancelledToken_StopsTaggedSetAndEvict_BeforeAnythingIsSent()
    {
        var cache = new ValkeyCacheManager<Person>(OfflineStore(), _options);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => cache.SetAsync("k", new Person(), null, ["a"], cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.EvictByTagAsync("a", cts.Token));
    }

    [Fact]
    public async Task TagCache_WithACustomImplementation_StillResolvesTheDefaultManager()
    {
        await using var provider = new ServiceCollection()
            .AddValkeyCacheManager("localhost:6379", o => o.CustomImplementation = typeof(FakeCustomCacheManager<>))
            .BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<FakeCustomCacheManager<Person>>(scope.ServiceProvider.GetRequiredService<IValkeyCacheManager<Person>>());
        Assert.IsType<ValkeyCacheManager<Person>>(scope.ServiceProvider.GetRequiredService<IValkeyTagCache<Person>>());
    }
}
