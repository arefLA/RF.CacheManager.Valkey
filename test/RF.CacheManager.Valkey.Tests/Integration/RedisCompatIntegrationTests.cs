using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RF.CacheManager.Valkey.Extensions;
using RF.CacheManager.Valkey.Interfaces;
using RF.CacheManager.Valkey.Internal;
using RF.CacheManager.Valkey.Tests.Fakers;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests.Integration;

/// <summary>
/// F-3: data written by Microsoft's Redis cache (<c>RedisCache</c>, which CacheManager.Redis uses) is read by this package,
/// on a real Redis server (REDIS_URL). Same storage format: a hash with <c>data</c>, <c>absexp</c> and <c>sldexp</c>.
/// </summary>
public class RedisCompatIntegrationTests : ServerIntegrationBase, IDisposable
{
    private readonly RedisCache _redis;

    public RedisCompatIntegrationTests() : base(Parse(Servers.RedisUrl))
    {
        _redis = new RedisCache(Options.Create(new RedisCacheOptions
        {
            Configuration = Servers.RedisUrl ?? Servers.Placeholder,
            InstanceName = Prefix
        }));
    }

    public void Dispose() => _redis.Dispose();

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Text(byte[]? bytes) => Encoding.UTF8.GetString(bytes!);

    private async Task<TimeSpan?> Ttl(string key)
        => await (await Db()).KeyTimeToLiveAsync(new ValkeyKey(FullKey(key)));

    /// <summary>A hash with only the given fields, as another writer might leave it.</summary>
    private async Task WriteHash(string key, params (string Field, ValkeyValue Value)[] fields)
        => await (await Db()).HashSetAsync(new ValkeyKey(FullKey(key)),
            fields.Select(f => new HashEntry(f.Field, f.Value)).ToArray());

    [RedisCompatFact]
    public async Task AbsoluteSlidingAndNoExpiry_WrittenByRedisCache_AreRead()
    {
        await _redis.SetAsync("abs", Bytes("a"), new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) });
        await _redis.SetAsync("sld", Bytes("s"), new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) });
        await _redis.SetAsync("both", Bytes("b"), new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10), SlidingExpiration = TimeSpan.FromMinutes(5)
        });
        await _redis.SetAsync("none", Bytes("n"), new DistributedCacheEntryOptions());

        Assert.Equal("a", Text(await Store.GetAsync("abs")));
        Assert.Equal("s", Text(await Store.GetAsync("sld")));
        Assert.Equal("b", Text(await Store.GetAsync("both")));
        Assert.Equal("n", Text(await Store.GetAsync("none")));
        Assert.Null(await Store.GetAsync("missing"));
    }

    [RedisCompatFact]
    public async Task Manager_ReadsAJsonValueWrittenByRedisCache()
    {
        await _redis.SetAsync("person", JsonSerializer.SerializeToUtf8Bytes(new Person { Id = 3, Name = "Ada" }),
            new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) });
        await using var provider = new ServiceCollection()
            .AddValkeyCacheManager(Servers.RedisUrl ?? Servers.Placeholder, o => o.InstanceName = Prefix)
            .BuildServiceProvider();

        var person = await provider.GetRequiredService<IValkeyCacheManager<Person>>().GetAsync("person");

        Assert.Equal(3, person!.Id);
        Assert.Equal("Ada", person.Name);
    }

    [RedisCompatFact]
    public async Task SlidingRead_RenewsTheKeyTime_OfAnEntryWrittenByRedisCache()
    {
        await _redis.SetAsync("sld", Bytes("s"), new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromSeconds(60) });
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        Assert.True((await Ttl("sld"))!.Value.TotalSeconds < 59.5); // time has passed

        Assert.NotNull(await Store.GetAsync("sld"));

        Assert.True((await Ttl("sld"))!.Value.TotalSeconds > 59.5); // the read renewed it
        Assert.True(await Store.RefreshAsync("sld"));
    }

    [RedisCompatFact]
    public async Task AbsoluteExpiryInThePast_IsAMiss_EvenWhileTheKeyStillExists()
    {
        var past = DateTimeOffset.UtcNow.AddMinutes(-1).UtcTicks;
        await WriteHash("old", ("data", Bytes("x")), ("absexp", past), ("sldexp", -1));

        Assert.Null(await Store.GetAsync("old"));
        Assert.False(await Store.RefreshAsync("old"));
    }

    [RedisCompatFact]
    public async Task Remove_OfAnEntryWrittenByRedisCache_Works()
    {
        await _redis.SetAsync("k", Bytes("x"), new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) });

        await Store.RemoveAsync("k");

        Assert.Null(await _redis.GetAsync("k"));
    }

    [RedisCompatFact]
    public async Task EvictByTag_LeavesAnEntryWithNoTagsField_AndDropsItsName()
    {
        await _redis.SetAsync("k", Bytes("x"), new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) });
        var db = await Db();
        var list = new ValkeyKey(TagKeys.ListKey(Prefix, "t"));
        await db.SortedSetAddAsync(list, FullKey("k"), ValkeyEntryStore.NoExpiryScore); // as if a stale name pointed at it

        var removed = await Store.EvictByTagAsync("t");

        Assert.Equal(0, removed); // the entry never carried the tag
        Assert.Equal("x", Text(await _redis.GetAsync("k")));
        Assert.Null(await db.SortedSetScoreAsync(list, FullKey("k")));
    }

    [RedisCompatFact]
    public async Task MissingFields_AreTreatedAsNone()
    {
        await WriteHash("data-only", ("data", Bytes("d")));
        await WriteHash("with-abs", ("data", Bytes("a")), ("absexp", DateTimeOffset.UtcNow.AddMinutes(5).UtcTicks));
        await WriteHash("with-sld", ("data", Bytes("s")), ("sldexp", TimeSpan.FromMinutes(5).Ticks));

        Assert.Equal("d", Text(await Store.GetAsync("data-only")));
        Assert.Equal("a", Text(await Store.GetAsync("with-abs")));
        Assert.Equal("s", Text(await Store.GetAsync("with-sld")));
        Assert.Null(await Ttl("data-only")); // no sliding window: the key time is left alone
        Assert.InRange((await Ttl("with-sld"))!.Value.TotalSeconds, 290, 300.01); // the read set it from the window

        Assert.True(await Store.RefreshAsync("with-abs"));
        Assert.True(await Store.RefreshAsync("with-sld"));
    }

    // Pins today's behaviour (finding F-29): Get returns a hash that has only "data", Refresh says the key is gone.
    // Microsoft's writer always sets both expiry fields, so Redis data does not hit this.
    [RedisCompatFact]
    public async Task DataOnlyHash_GetReturnsIt_RefreshReturnsFalse()
    {
        await WriteHash("data-only", ("data", Bytes("d")));

        Assert.Equal("d", Text(await Store.GetAsync("data-only")));
        Assert.False(await Store.RefreshAsync("data-only"));
    }

    [RedisCompatFact]
    public async Task EntryWrittenByThisPackage_IsReadByRedisCache()
    {
        await Store.SetAsync("k", Bytes("v"), new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) }, ["t"]);
        await Store.SetAsync("plain", Bytes("p"), new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) });

        Assert.Equal("v", Text(await _redis.GetAsync("k")));
        Assert.Equal("p", Text(await _redis.GetAsync("plain")));
        await _redis.RefreshAsync("k");
        Assert.NotNull(await Store.GetAsync("k"));
    }
}
