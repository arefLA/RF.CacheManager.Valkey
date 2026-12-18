using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using RF.CacheManager.Valkey.Internal;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests.Integration;

/// <summary>
/// A cluster of three masters, reached through one address. Entry keys and tag lists are different keys, so they sit in
/// different slots, and every command must name exactly one key.
/// </summary>
public class ClusterIntegrationTests() : ServerIntegrationBase(Parse(Servers.ClusterUrl))
{
    private static readonly byte[] Value = Encoding.UTF8.GetBytes("{}");

    // valkey-cli --cluster create splits 16384 slots evenly over three masters.
    private static int Node(string key) => Slot(key) switch { <= 5460 => 0, <= 10922 => 1, _ => 2 };

    /// <summary>CRC16 (XMODEM) of the key mod 16384. These keys have no <c>{}</c> hash tag.</summary>
    private static int Slot(string key)
    {
        ushort crc = 0;
        foreach (var b in Encoding.UTF8.GetBytes(key))
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }

        return crc % 16384;
    }

    private string ListKey(string tag) => TagKeys.ListKey(Prefix, tag);

    private async Task<bool> Exists(string key) => await (await Db()).KeyExistsAsync(new ValkeyKey(FullKey(key)));

    private async Task<bool> InList(string tag, string key)
        => await (await Db()).SortedSetScoreAsync(new ValkeyKey(ListKey(tag)), FullKey(key)) is not null;

    /// <summary>One entry name for each node, so a test is sure to touch all three.</summary>
    private string[] OneKeyPerNode()
    {
        var found = new string?[3];
        for (var i = 0; found.Any(k => k is null); i++)
        {
            var name = $"n{i}";
            found[Node(FullKey(name))] ??= name;
        }

        return found!;
    }

    private async Task WriteMany(IEnumerable<string> names, string tag)
    {
        foreach (var chunk in names.Chunk(100))
            await Task.WhenAll(chunk.Select(name => Store.SetAsync(name, Value, [tag])));
    }

    [ClusterIntegrationFact]
    public async Task EntriesAndTagLists_LandOnAllThreeNodes()
    {
        var names = Enumerable.Range(0, 60).Select(i => $"e{i}").ToArray();
        await WriteMany(names, "t");

        Assert.Equal([0, 1, 2], names.Select(n => Node(FullKey(n))).Distinct().Order().ToArray());
        Assert.Contains(names, n => Slot(FullKey(n)) != Slot(ListKey("t"))); // the list is not beside every entry
        foreach (var name in names) Assert.NotNull(await Store.GetAsync(name));
    }

    [ClusterIntegrationFact]
    public async Task SetGetRemove_WorkOnEveryNode()
    {
        foreach (var name in OneKeyPerNode())
        {
            await Store.SetAsync(name, Value, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) });
            Assert.NotNull(await Store.GetAsync(name));

            var ttl = await (await Db()).KeyTimeToLiveAsync(new ValkeyKey(FullKey(name)));
            Assert.InRange(ttl!.Value.TotalSeconds, 200, 300.01);

            Assert.True(await Store.RemoveAsync(name));
            Assert.False(await Store.RemoveAsync(name));
            Assert.Null(await Store.GetAsync(name));
        }
    }

    [ClusterIntegrationFact]
    public async Task SlidingRead_KeepsTheEntryAlive_OnEveryNode()
    {
        var names = OneKeyPerNode();
        foreach (var name in names)
            await Store.SetAsync(name, Value, new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromSeconds(3) });

        await Task.Delay(TimeSpan.FromSeconds(2));
        foreach (var name in names) Assert.NotNull(await Store.GetAsync(name)); // the script runs and renews the time
        await Task.Delay(TimeSpan.FromSeconds(2)); // 4 s after the write: only a renewed entry is still there
        foreach (var name in names) Assert.NotNull(await Store.GetAsync(name));

        await Task.Delay(TimeSpan.FromSeconds(3.5));
        foreach (var name in names) Assert.Null(await Store.GetAsync(name));
    }

    [ClusterIntegrationFact]
    public async Task EvictByTag_RemovesEntriesInEverySlot_AndTheList()
    {
        var names = Enumerable.Range(0, 60).Select(i => $"e{i}").ToArray();
        await WriteMany(names, "t");
        Assert.Equal(3, names.Select(n => Node(FullKey(n))).Distinct().Count());

        var removed = await Store.EvictByTagAsync("t");

        Assert.Equal(60, removed);
        foreach (var name in names) Assert.False(await Exists(name), name);
        Assert.False(await (await Db()).KeyExistsAsync(new ValkeyKey(ListKey("t"))));
    }

    [ClusterIntegrationFact]
    public async Task EvictByTag_OverSeveralPages_RunsManyCommandsInParallel()
    {
        var names = Enumerable.Range(0, 1200).Select(i => $"e{i}").ToArray(); // the page size is 500
        await WriteMany(names, "big");

        var removed = await Store.EvictByTagAsync("big");

        Assert.Equal(1200, removed);
        // In chunks: Glide refuses more than 1000 requests at once ("Reached maximum inflight requests").
        foreach (var chunk in names.Chunk(100))
            Assert.DoesNotContain(true, await Task.WhenAll(chunk.Select(Exists)));
        Assert.False(await (await Db()).KeyExistsAsync(new ValkeyKey(ListKey("big"))));
    }

    [ClusterIntegrationFact]
    public async Task EvictByTag_KeepsAnEntryRewrittenWithoutTheTag()
    {
        var names = OneKeyPerNode();
        foreach (var name in names) await Store.SetAsync(name, Value, ["t"]);
        await Store.SetAsync(names[1], Value, options: null); // same key, no tag now

        var removed = await Store.EvictByTagAsync("t");

        Assert.Equal(2, removed);
        Assert.True(await Exists(names[1]));
        Assert.False(await Exists(names[0]));
        Assert.False(await Exists(names[2]));
    }

    [ClusterIntegrationFact]
    public async Task Remove_OfATaggedEntry_TakesItsNameOffTheList()
    {
        var names = OneKeyPerNode();
        foreach (var name in names) await Store.SetAsync(name, Value, ["t"]);

        await Store.RemoveAsync(names[0]);

        Assert.False(await InList("t", names[0]));
        Assert.True(await InList("t", names[1]));
        Assert.True(await InList("t", names[2]));
    }
}
