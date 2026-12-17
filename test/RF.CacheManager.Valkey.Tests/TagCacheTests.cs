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

    private IValkeyTagEvictor Evictor() => new ValkeyTagEvictor(_store);

    [Fact]
    public async Task TaggedSet_SendsTagsAndValueToTheStore()
    {
        var options = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(1) };

        await Cache<Person>().SetAsync("k", new Person { Id = 1 }, ["a", "b"], options);

        Assert.Equal(["a", "b"], _store.Tags["k"]);
        Assert.Same(options, _store.LastOptions["k"]);
        Assert.NotNull(await Cache<Person>().GetAsync("k"));
    }

    [Fact]
    public async Task TaggedSet_NullOptions_UseTheDefaults()
    {
        _options.DefaultCacheOptions = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) };

        await Cache<Person>().SetAsync("k", new Person(), ["a"]);

        Assert.Same(_options.DefaultCacheOptions, _store.LastOptions["k"]);
    }

    [Fact]
    public async Task TaggedSet_BadInput_ThrowsBeforeTheStoreIsCalled()
    {
        var cache = Cache<Person>();

        await Assert.ThrowsAsync<ArgumentException>(() => cache.SetAsync(" ", new Person(), ["a"]));
        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.SetAsync("k", null!, ["a"]));
        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.SetAsync("k", new Person(), (IReadOnlyCollection<string>)null!));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.SetAsync("k", new Person(), [""]));
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task TaggedSet_StillRunsTheSubclassDataLossCheck()
    {
        _options.ThrowOnSubclassDataLoss = true;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Cache<Animal>().SetAsync("k", new Dog(), ["a"]));
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task Evict_RemovesEntriesOfAnyType()
    {
        await Cache<Person>().SetAsync("p", new Person(), ["user:1"]);
        await Cache<Animal>().SetAsync("a", new Animal(), ["user:1"]);
        await Cache<Animal>().SetAsync("other", new Animal(), ["user:2"]);

        var removed = await Evictor().EvictByTagAsync("user:1");

        Assert.Equal(2, removed);
        Assert.Equal(["other"], _store.Entries.Keys);
    }

    [Fact]
    public async Task Evict_UnknownTag_ReturnsZero_AndKeepsEveryEntry()
    {
        await Cache<Person>().SetAsync("p", new Person(), ["user:1"]);

        var removed = await Evictor().EvictByTagAsync("nobody");

        Assert.Equal(0, removed);
        Assert.Equal(["p"], _store.Entries.Keys);
    }

    [Fact]
    public async Task Evict_AfterTheEntryWasRemoved_DoesNotCountIt()
    {
        var cache = Cache<Person>();
        await cache.SetAsync("p", new Person(), ["user:1"]);
        await cache.SetAsync("q", new Person(), ["user:1"]);

        Assert.True(await cache.RemoveAsync("p"));

        Assert.Equal(1, await Evictor().EvictByTagAsync("user:1"));
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task Set_ReservedKey_ThrowsInTheManager_BeforeAnyStoreIsCalled()
    {
        // FakeEntryStore does not check reserved keys, so only the manager's own check can make these throw.
        var cache = Cache<Person>();
        var key = TagKeys.ReservedPrefix + "x";

        await Assert.ThrowsAsync<ArgumentException>(() => cache.SetAsync(key, new Person()));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.SetAsync(key, new Person(), ["a"]));
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task TaggedSet_NullKey_ThrowsBeforeTheStoreIsCalled()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => Cache<Person>().SetAsync(null!, new Person(), ["a"]));
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task Resolves_TheEvictor_FromDependencyInjection()
    {
        await using var provider = new ServiceCollection().AddValkeyCacheManager("localhost:6379").BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<ValkeyTagEvictor>(scope.ServiceProvider.GetRequiredService<IValkeyTagEvictor>());
    }

    // The reserved-key checks run before any connection is made, so a connection that must never connect proves it.
    private static ValkeyEntryStore OfflineStore()
        => new(new ValkeyConnection(() => throw new InvalidOperationException("must not connect")), "app:");

    [Fact]
    public async Task ReservedKey_ThrowsOnEveryStoreMethod()
    {
        var store = OfflineStore();
        var key = TagKeys.ReservedPrefix + "user:1";

        await Assert.ThrowsAsync<ArgumentException>(() => store.SetAsync(key, [1], options: null));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SetAsync(key, [1], ["a"]));
        await Assert.ThrowsAsync<ArgumentException>(() => store.RemoveAsync(key));
        await Assert.ThrowsAsync<ArgumentException>(() => store.RefreshAsync(key));
        await Assert.ThrowsAsync<ArgumentException>(() => store.GetAsync(key));
    }

    [Fact]
    public async Task ReservedKey_ThrowsOnEveryManagerMethod()
    {
        var cache = new ValkeyCacheManager<Person>(OfflineStore(), _options);
        var key = TagKeys.ReservedPrefix + "x";

        await Assert.ThrowsAsync<ArgumentException>(() => cache.GetAsync(key));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.RefreshAsync(key));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.RemoveAsync(key));
    }

    [Fact]
    public async Task BadTags_ThrowBeforeTheStoreConnects()
    {
        var store = OfflineStore();

        await Assert.ThrowsAsync<ArgumentException>(() => store.SetAsync("k", [1], [" bad"]));
        await Assert.ThrowsAsync<ArgumentException>(() => store.EvictByTagAsync(""));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.SetAsync("k", [1], ["a"],
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.Zero }));
    }

    [Fact]
    public async Task TypicalUse_ThroughTheInterface_WithPlainCollections()
    {
        IValkeyCacheManager<Person> cache = Cache<Person>();
        IValkeyTagEvictor evictor = Evictor();
        var options = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) };

        await cache.SetAsync("p1", new Person { Id = 1, Name = "Ada" }, new List<string> { "user:1" }, options);
        await cache.SetAsync("p2", new Person { Id = 2, Name = "Bob" }, new HashSet<string> { "user:1", "all" }, options);
        await cache.SetAsync("p3", new Person { Id = 3, Name = "Cy" }, new[] { "user:3" }, options);

        Assert.Equal(2, await evictor.EvictByTagAsync("user:1"));
        Assert.Equal(["p3"], _store.Entries.Keys);
    }

    [Fact]
    public async Task TaggedSet_EmptyTagList_IsStored()
    {
        await Cache<Person>().SetAsync("k", new Person { Id = 1 }, Array.Empty<string>());

        Assert.Empty(_store.Tags["k"]);
        Assert.Contains("k", _store.Entries.Keys);
    }

    [Fact]
    public async Task TaggedSet_MoreThan32Tags_Throws()
    {
        var tags = Enumerable.Range(0, 33).Select(i => $"t{i}").ToList();

        await Assert.ThrowsAsync<ArgumentException>(() => Cache<Person>().SetAsync("k", new Person(), tags));
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task TaggedSet_ReservedKey_Throws()
    {
        var cache = new ValkeyCacheManager<Person>(OfflineStore(), _options);

        await Assert.ThrowsAsync<ArgumentException>(
            () => cache.SetAsync(TagKeys.ReservedPrefix + "x", new Person(), ["a"]));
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
        var cache = new ValkeyTagEvictor(OfflineStore());

        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.EvictByTagAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.EvictByTagAsync("  "));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.EvictByTagAsync(new string('a', 257)));
    }

    [Fact]
    public async Task CancelledToken_StopsTaggedSetAndEvict_BeforeAnythingIsSent()
    {
        var cache = new ValkeyCacheManager<Person>(OfflineStore(), _options);
        var evictor = new ValkeyTagEvictor(OfflineStore());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => cache.SetAsync("k", new Person(), ["a"], cancellationToken: cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => evictor.EvictByTagAsync("a", cts.Token));
    }

    [Fact]
    public async Task CustomImplementation_SeesTaggedWrites_AndTheEvictorStillResolves()
    {
        await using var provider = new ServiceCollection()
            .AddValkeyCacheManager("localhost:6379", o => o.CustomImplementation = typeof(FakeCustomCacheManager<>))
            .BuildServiceProvider();
        using var scope = provider.CreateScope();

        var manager = scope.ServiceProvider.GetRequiredService<IValkeyCacheManager<Person>>();
        Assert.IsType<FakeCustomCacheManager<Person>>(manager);
        Assert.IsType<ValkeyTagEvictor>(scope.ServiceProvider.GetRequiredService<IValkeyTagEvictor>());

        var before = FakeCustomCacheManager<Person>.Calls;
        // An empty tag is rejected before any connection is made, but the decorator has already counted the call.
        await Assert.ThrowsAsync<ArgumentException>(() => manager.SetAsync("k", new Person(), [""]));
        Assert.Equal(before + 1, FakeCustomCacheManager<Person>.Calls);
    }
}
