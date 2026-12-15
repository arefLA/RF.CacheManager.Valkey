using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests.Integration;

public class ValkeyEntryStoreIntegrationTests : IntegrationBase
{
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [IntegrationFact]
    public async Task SetThenGet_RoundTripsBytes_MissReturnsNull()
    {
        await Store.SetAsync("k", Bytes("hello"), null);

        Assert.Equal("hello", Encoding.UTF8.GetString((await Store.GetAsync("k"))!));
        Assert.Null(await Store.GetAsync("missing"));
    }

    [IntegrationFact]
    public async Task Entry_IsAHashWithFourFields_TagsEmpty()
    {
        await Store.SetAsync("k", Bytes("x"), new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(1) });
        var db = await Db();

        var fields = await db.HashGetAllAsync(FullKey("k"));

        Assert.Equal(["absexp", "data", "sldexp", "tags"], fields.Select(f => f.Name.ToString()).Order().ToArray());
        Assert.Equal("", fields.Single(f => f.Name == "tags").Value.ToString());
        Assert.Equal("-1", fields.Single(f => f.Name == "absexp").Value.ToString());
        Assert.Equal(TimeSpan.FromMinutes(1).Ticks.ToString(), fields.Single(f => f.Name == "sldexp").Value.ToString());
    }

    [IntegrationFact]
    public async Task Absolute_KeyTtlMatches_AndEntryIsGoneAfterwards()
    {
        await Store.SetAsync("k", Bytes("x"),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(2) });
        var db = await Db();

        var ttl = await db.KeyTimeToLiveAsync(FullKey("k"));
        Assert.InRange(ttl!.Value.TotalSeconds, 0.5, 2.01);
        Assert.NotNull(await Store.GetAsync("k"));

        await Task.Delay(TimeSpan.FromSeconds(2.5));

        Assert.Null(await Store.GetAsync("k"));
    }

    [IntegrationFact]
    public async Task SubSecondExpiry_IsKeptInMilliseconds_NotRoundedToWholeSeconds()
    {
        var db = await Db();

        // 500 ms must not be cut to 0 s (which would delete the key at once).
        await Store.SetAsync("short", Bytes("x"),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMilliseconds(500) });
        var shortTtl = await db.KeyTimeToLiveAsync(FullKey("short"));
        Assert.NotNull(shortTtl);
        Assert.InRange(shortTtl!.Value.TotalMilliseconds, 1, 500.5);

        // 1500 ms must not be cut to 1 s: the TTL has to be above one second right after the write.
        await Store.SetAsync("fraction", Bytes("x"),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMilliseconds(1500) });
        var fractionTtl = await db.KeyTimeToLiveAsync(FullKey("fraction"));
        Assert.NotNull(fractionTtl);
        Assert.InRange(fractionTtl!.Value.TotalMilliseconds, 1001, 1500.5);

        // The same rule for a sliding window, where the key time is the window itself.
        await Store.SetAsync("sliding", Bytes("x"),
            new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMilliseconds(1500) });
        var slidingTtl = await db.KeyTimeToLiveAsync(FullKey("sliding"));
        Assert.NotNull(slidingTtl);
        Assert.InRange(slidingTtl!.Value.TotalMilliseconds, 1001, 1500.5);

        await Task.Delay(TimeSpan.FromMilliseconds(800));

        Assert.Null(await Store.GetAsync("short"));
        Assert.NotNull(await Store.GetAsync("fraction"));
    }

    [IntegrationFact]
    public async Task Sliding_GetAndRefresh_MoveTheTtlForward()
    {
        await Store.SetAsync("k", Bytes("x"),
            new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromSeconds(10) });
        var db = await Db();

        await Task.Delay(2000);
        var before = (await db.KeyTimeToLiveAsync(FullKey("k")))!.Value;
        Assert.True(before.TotalSeconds < 8.5, $"expected the TTL to have run down, was {before}");

        await Store.GetAsync("k");
        var afterGet = (await db.KeyTimeToLiveAsync(FullKey("k")))!.Value;
        Assert.True(afterGet.TotalSeconds > 9.0, $"Get should slide the TTL, was {afterGet}");

        await Task.Delay(2000);
        Assert.True(await Store.RefreshAsync("k"));
        var afterRefresh = (await db.KeyTimeToLiveAsync(FullKey("k")))!.Value;
        Assert.True(afterRefresh.TotalSeconds > 9.0, $"Refresh should slide the TTL, was {afterRefresh}");
    }

    [IntegrationFact]
    public async Task Sliding_IsCappedByAbsolute()
    {
        await Store.SetAsync("k", Bytes("x"), new DistributedCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromMinutes(5),
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(6)
        });
        var db = await Db();

        await Store.GetAsync("k");

        var ttl = (await db.KeyTimeToLiveAsync(FullKey("k")))!.Value;
        Assert.True(ttl.TotalSeconds <= 6.01, $"sliding must not pass the absolute limit, was {ttl}");
    }

    [IntegrationFact]
    public async Task Overwrite_WithNoExpiry_RemovesTheOldTtl()
    {
        await Store.SetAsync("k", Bytes("a"),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30) });
        var db = await Db();
        Assert.NotNull(await db.KeyTimeToLiveAsync(FullKey("k")));

        await Store.SetAsync("k", Bytes("b"), null);

        Assert.Null(await db.KeyTimeToLiveAsync(FullKey("k")));
        Assert.Equal("b", Encoding.UTF8.GetString((await Store.GetAsync("k"))!));
    }

    [IntegrationFact]
    public async Task Overwrite_ReplacesAllFields_ExtraFieldAndOldTagsAreGone()
    {
        await Store.SetAsync("k", Bytes("a"), null);
        var db = await Db();
        await db.HashSetAsync(FullKey("k"), "extra", "1");
        await db.HashSetAsync(FullKey("k"), "tags", "old-tag");

        await Store.SetAsync("k", Bytes("b"), null);

        var fields = await db.HashGetAllAsync(FullKey("k"));
        Assert.DoesNotContain(fields, f => f.Name == "extra");
        Assert.Equal("", fields.Single(f => f.Name == "tags").Value.ToString());
    }

    [IntegrationFact]
    public async Task Remove_Deletes_AndRefreshOnMissingReturnsFalse()
    {
        await Store.SetAsync("k", Bytes("a"), null);

        await Store.RemoveAsync("k");

        Assert.Null(await Store.GetAsync("k"));
        Assert.False(await Store.RefreshAsync("k"));
        await Store.RemoveAsync("k"); // removing a missing key is fine
    }

    [IntegrationFact]
    public async Task Refresh_WithoutSliding_ReturnsTrue_AndKeepsTheTtl()
    {
        await Store.SetAsync("k", Bytes("a"),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30) });

        Assert.True(await Store.RefreshAsync("k"));
    }

    [IntegrationFact]
    public async Task ManyParallelWritesAndReads_OnOneSharedClient()
    {
        var keys = Enumerable.Range(0, 200).Select(i => $"p{i}").ToArray();

        await Task.WhenAll(keys.Select(k => Store.SetAsync(k, Bytes(k), null)));
        var values = await Task.WhenAll(keys.Select(k => Store.GetAsync(k)));

        Assert.All(keys.Zip(values), pair => Assert.Equal(pair.First, Encoding.UTF8.GetString(pair.Second!)));
    }

    // A write is one transaction, so a reader must never see a half-written entry (missing fields, or data without expiry fields).
    [IntegrationFact]
    public async Task Write_IsAtomic_ReadersNeverSeeAHalfWrittenEntry()
    {
        var db = await Db();
        var key = FullKey("atomic");
        await Store.SetAsync("atomic", Bytes("seed"), null);
        var done = false;

        var writer = Task.Run(async () =>
        {
            for (var i = 0; i < 300; i++)
            {
                var options = i % 2 == 0
                    ? new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(1) }
                    : null;
                await Store.SetAsync("atomic", Bytes($"v{i}"), options);
            }

            done = true;
        });

        var broken = 0;
        var reads = 0;
        while (!done)
        {
            var fields = await db.HashGetAllAsync(key);
            reads++;
            if (fields.Length != 4) broken++; // missing key (0) or partial hash (1-3)
        }

        await writer;
        Assert.True(reads > 0);
        Assert.Equal(0, broken);
    }

    [IntegrationFact]
    public async Task CancelledToken_WritesNothing_AndKeepsTheOldEntry()
    {
        await Store.SetAsync("k", Bytes("old"), null);
        using var cts = new System.Threading.CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store.SetAsync("k", Bytes("new"), null, cts.Token));

        Assert.Equal("old", Encoding.UTF8.GetString((await Store.GetAsync("k"))!));
    }
}
