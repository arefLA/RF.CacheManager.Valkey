using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using RF.CacheManager.Valkey.Internal;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests.Integration;

/// <summary>Tag eviction against a real server (VALKEY_URL).</summary>
public class TagEvictionIntegrationTests : IntegrationBase
{
    private static readonly byte[] Value = Encoding.UTF8.GetBytes("{}");

    private string ListKey(string tag) => TagKeys.ListKey(Prefix, tag);

    private async Task<bool> Exists(string key) => await (await Db()).KeyExistsAsync(new ValkeyKey(FullKey(key)));

    private async Task<TimeSpan?> ListTtl(string tag)
        => await (await Db()).KeyTimeToLiveAsync(new ValkeyKey(ListKey(tag)));

    private async Task<bool> InList(string tag, string key)
        => await (await Db()).SortedSetScoreAsync(new ValkeyKey(ListKey(tag)), FullKey(key)) is not null;

    private async Task<double?> Score(string tag, string key)
        => await (await Db()).SortedSetScoreAsync(new ValkeyKey(ListKey(tag)), FullKey(key));

    private static DistributedCacheEntryOptions Absolute(TimeSpan span)
        => new() { AbsoluteExpirationRelativeToNow = span };

    [IntegrationFact]
    public async Task Write_PrunesNamesOfEntriesThatExpired_AndKeepsTheRest()
    {
        Store.PruneMargin = TimeSpan.Zero;
        await Store.SetAsync("long", Value, Absolute(TimeSpan.FromMinutes(10)), ["t"]);
        await Store.SetAsync("slide", Value, new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(10) }, ["t"]);
        await Store.SetAsync("none", Value, null, ["t"]);
        await Store.SetAsync("dead", Value, Absolute(TimeSpan.FromMilliseconds(200)), ["t"]);
        await Task.Delay(500);
        Assert.True(await InList("t", "dead")); // nothing has pruned it yet

        await Store.SetAsync("new", Value, Absolute(TimeSpan.FromMinutes(10)), ["t"]);

        Assert.False(await InList("t", "dead"));
        foreach (var name in new[] { "long", "slide", "none", "new" }) Assert.True(await InList("t", name), name);
        Assert.Equal(4, await (await Db()).SortedSetLengthAsync(new ValkeyKey(ListKey("t"))));
    }

    [IntegrationFact]
    public async Task Write_DoesNotPruneAName_InsideTheClockMargin()
    {
        await Store.SetAsync("keeper", Value, Absolute(TimeSpan.FromMinutes(10)), ["t"]); // keeps the list itself alive
        await Store.SetAsync("a", Value, Absolute(TimeSpan.FromMilliseconds(200)), ["t"]);
        await Task.Delay(500);

        await Store.SetAsync("b", Value, Absolute(TimeSpan.FromMinutes(10)), ["t"]);

        Assert.True(await InList("t", "a")); // expired 0.3 s ago, margin is 60 s
    }

    [IntegrationFact]
    public async Task Score_IsTheAbsoluteExpiryInMilliseconds_OrTheNoExpiryScore()
    {
        var before = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds();
        await Store.SetAsync("a", Value, Absolute(TimeSpan.FromMinutes(10)), ["t"]);
        await Store.SetAsync("b", Value, null, ["t"]);

        Assert.InRange((await Score("t", "a"))!.Value, before, before + 5000);
        Assert.Equal(ValkeyEntryStore.NoExpiryScore, await Score("t", "b"));
    }

    [IntegrationFact]
    public async Task Rewrite_WithAShorterExpiry_DoesNotLowerTheScore()
    {
        await Store.SetAsync("a", Value, Absolute(TimeSpan.FromMinutes(10)), ["t"]);
        var first = await Score("t", "a");

        await Store.SetAsync("a", Value, Absolute(TimeSpan.FromMinutes(1)), ["t"]);

        Assert.Equal(first, await Score("t", "a"));
    }

    [IntegrationFact]
    public async Task Evict_ReturnsOnlyLiveEntries_WhenTheListHoldsDeadNames()
    {
        await Store.SetAsync("dead", Value, Absolute(TimeSpan.FromMilliseconds(200)), ["t"]);
        await Store.SetAsync("live", Value, null, ["t"]);
        await Task.Delay(500);

        Assert.Equal(1, await Store.EvictByTagAsync("t"));
        Assert.False(await InList("t", "dead"));
        Assert.False(await InList("t", "live"));
        Assert.False(await Exists("live"));
    }

    [IntegrationFact]
    public async Task Evict_RemovesTaggedEntries_AndKeepsOthers()
    {
        await Store.SetAsync("a", Value, null, ["t"]);
        await Store.SetAsync("b", Value, null, ["t", "u"]);
        await Store.SetAsync("c", Value, null, ["u"]);
        await Store.SetAsync("plain", Value, null);

        Assert.Equal(2, await Store.EvictByTagAsync("t"));

        Assert.False(await Exists("a"));
        Assert.False(await Exists("b"));
        Assert.True(await Exists("c"));
        Assert.True(await Exists("plain"));
        Assert.Equal(1, await Store.EvictByTagAsync("u")); // "b" is already gone
    }

    [IntegrationFact]
    public async Task Evict_EitherTagRemovesAnEntryWithTwoTags()
    {
        await Store.SetAsync("a", Value, null, ["t1", "t2"]);

        Assert.Equal(1, await Store.EvictByTagAsync("t2"));
        Assert.False(await Exists("a"));
    }

    [IntegrationFact]
    public async Task Evict_EntryExpiredOnItsOwn_ReturnsZero()
    {
        await Store.SetAsync("a", Value, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMilliseconds(200) }, ["t"]);
        await Task.Delay(500);

        Assert.Equal(0, await Store.EvictByTagAsync("t"));
        Assert.False(await InList("t", "a")); // the dead name was cleaned
    }

    [IntegrationFact]
    public async Task Evict_NothingTagged_ReturnsZero()
        => Assert.Equal(0, await Store.EvictByTagAsync("nobody"));

    [IntegrationFact]
    public async Task Tags_AreCaseSensitive_AndSeparatePerPrefix()
    {
        await Store.SetAsync("a", Value, null, ["Tag"]);
        var other = new ValkeyEntryStore(Connection, Prefix + "other:");
        await other.SetAsync("a", Value, null, ["Tag"]);

        Assert.Equal(0, await Store.EvictByTagAsync("tag"));
        Assert.Equal(1, await Store.EvictByTagAsync("Tag"));
        Assert.NotNull(await other.GetAsync("a"));
    }

    [IntegrationFact]
    public async Task OverwriteWithOtherTags_OrNone_IsNotEvictedByTheOldTag()
    {
        await Store.SetAsync("a", Value, null, ["old"]);
        await Store.SetAsync("a", Value, null, ["new"]);
        await Store.SetAsync("b", Value, null, ["old"]);
        await Store.SetAsync("b", Value, null);

        Assert.Equal(0, await Store.EvictByTagAsync("old"));
        Assert.True(await Exists("a"));
        Assert.True(await Exists("b"));
        Assert.Equal(1, await Store.EvictByTagAsync("new"));
    }

    [IntegrationFact]
    public async Task Remove_TaggedEntry_RemovesItsNameFromEveryList()
    {
        await Store.SetAsync("a", Value, null, ["t1", "t2"]);
        Assert.True(await InList("t1", "a"));

        await Store.RemoveAsync("a");

        Assert.False(await InList("t1", "a"));
        Assert.False(await InList("t2", "a"));
    }

    [IntegrationFact]
    public async Task Remove_UntaggedEntry_AndMissingEntry_Work()
    {
        await Store.SetAsync("a", Value, null);
        await Store.RemoveAsync("a");
        await Store.RemoveAsync("never-existed");

        Assert.False(await Exists("a"));
    }

    [IntegrationFact]
    public async Task Remove_NotAHash_StillDeletes()
    {
        await (await Db()).StringSetAsync(new ValkeyKey(FullKey("s")), "text");

        await Store.RemoveAsync("s");

        Assert.False(await Exists("s"));
    }

    [IntegrationFact]
    public async Task Evict_MoreThanOnePage_RemovesEverything()
    {
        await Task.WhenAll(Enumerable.Range(0, 1200).Select(i => Store.SetAsync($"k{i}", Value, null, ["big"])));

        Assert.Equal(1200, await Store.EvictByTagAsync("big"));
        Assert.Equal(0, await (await Db()).SortedSetLengthAsync(new ValkeyKey(ListKey("big"))));
    }

    [IntegrationFact]
    public async Task ListExpiry_FollowsTheLongestPossibleMember()
    {
        var options = (TimeSpan span) => new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = span };

        await Store.SetAsync("a", Value, options(TimeSpan.FromMinutes(10)), ["t"]);
        var first = await ListTtl("t");
        Assert.InRange(first!.Value.TotalMinutes, 9.5, 10);

        await Store.SetAsync("b", Value, options(TimeSpan.FromMinutes(60)), ["t"]);
        Assert.InRange((await ListTtl("t"))!.Value.TotalMinutes, 59, 60); // extended

        await Store.SetAsync("c", Value, options(TimeSpan.FromMinutes(1)), ["t"]);
        Assert.InRange((await ListTtl("t"))!.Value.TotalMinutes, 59, 60); // not shortened
    }

    [IntegrationFact]
    public async Task ListExpiry_SlidingOnlyOrNoExpiry_GetsAFarFutureExpiry_ThatNothingShortens()
    {
        await Store.SetAsync("a", Value, new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromSeconds(30) }, ["s"]);
        Assert.True((await ListTtl("s"))!.Value.TotalDays > 365 * 40);

        await Store.SetAsync("b", Value, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1) }, ["s"]);
        Assert.True((await ListTtl("s"))!.Value.TotalDays > 365 * 40);

        await Store.SetAsync("c", Value, null, ["n"]);
        Assert.True((await ListTtl("n"))!.Value.TotalDays > 365 * 40);
    }

    [IntegrationFact]
    public async Task SlidingEntry_KeptAliveByReads_IsStillEvicted()
    {
        await Store.SetAsync("a", Value, new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromSeconds(2) }, ["t"]);
        for (var i = 0; i < 4; i++)
        {
            await Task.Delay(1000);
            Assert.NotNull(await Store.GetAsync("a")); // alive well past its first 2 seconds
        }

        Assert.Equal(1, await Store.EvictByTagAsync("t"));
    }

    [IntegrationFact]
    public async Task FailureBeforeTheEntryIsWritten_LeavesNoEntry_AndOnlyHarmlessNames()
    {
        Store.AfterNamesAdded = () => throw new InvalidOperationException("injected");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.SetAsync("a", Value, null, ["t"]));

        Assert.False(await Exists("a"));
        Store.AfterNamesAdded = null;
        Assert.Equal(0, await Store.EvictByTagAsync("t"));
        Assert.False(await InList("t", "a"));
    }

    [IntegrationFact]
    public async Task FailedOverwrite_OfATaggedEntry_StillEvictsByTag()
    {
        await Store.SetAsync("a", Value, null, ["t"]);
        Store.AfterNamesAdded = () => throw new InvalidOperationException("injected");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.SetAsync("a", Value, null, ["t"]));
        Store.AfterNamesAdded = null;

        Assert.True(await Exists("a"));
        Assert.True(await InList("t", "a"));
        Assert.Equal(1, await Store.EvictByTagAsync("t"));
    }

    [IntegrationFact]
    public async Task EvictBetweenNamesAndWrite_DoesNotLeaveAnEntryWithoutAName()
    {
        // An evict removes the name after step 1 and before step 2; step 3 must put it back.
        Store.AfterNamesAdded = async () =>
        {
            Store.AfterNamesAdded = null;
            await Store.EvictByTagAsync("t");
            Assert.False(await InList("t", "a"));
        };

        await Store.SetAsync("a", Value, null, ["t"]);

        Assert.True(await Exists("a"));
        Assert.True(await InList("t", "a"));
        Assert.Equal(1, await Store.EvictByTagAsync("t"));
    }

    [IntegrationFact]
    public async Task ConcurrentSetsAndEvicts_NeverLeaveAnEntryWithoutAName()
    {
        const int keys = 200;
        var writers = Enumerable.Range(0, keys).Select(i => Task.Run(async () =>
        {
            for (var round = 0; round < 5; round++) await Store.SetAsync($"k{i}", Value, null, ["t"]);
        }));
        var evictors = Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            for (var round = 0; round < 10; round++) await Store.EvictByTagAsync("t");
        }));

        await Task.WhenAll(writers.Concat(evictors));

        for (var i = 0; i < keys; i++)
            if (await Exists($"k{i}")) Assert.True(await InList("t", $"k{i}"), $"k{i} exists without a name");

        // One final evict removes everything that is left.
        await Store.EvictByTagAsync("t");
        for (var i = 0; i < keys; i++) Assert.False(await Exists($"k{i}"), $"k{i} survived the final evict");
    }

    [IntegrationFact]
    public async Task ReservedKey_CannotTouchATagList()
    {
        await Store.SetAsync("a", Value, null, ["t"]);

        await Assert.ThrowsAsync<ArgumentException>(() => Store.SetAsync(TagKeys.ReservedPrefix + "t", Value, null));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.RemoveAsync(TagKeys.ReservedPrefix + "t"));

        Assert.True(await InList("t", "a"));
    }
}
