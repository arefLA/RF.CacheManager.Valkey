using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using RF.CacheManager.Valkey.Interfaces;

namespace RF.CacheManager.Valkey.Tests.Fakers;

/// <summary>An in-memory store, so manager and DI tests need no server. Expiry is only recorded, not applied.</summary>
public sealed class FakeEntryStore : IValkeyEntryStore
{
    public ConcurrentDictionary<string, byte[]> Entries { get; } = new();
    public ConcurrentDictionary<string, DistributedCacheEntryOptions?> LastOptions { get; } = new();
    public ConcurrentDictionary<string, string[]> Tags { get; } = new();
    public int FactoryCalls;

    public Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken = default)
        => Task.FromResult(Entries.TryGetValue(key, out var value) ? value : null);

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions? options,
        CancellationToken cancellationToken = default)
    {
        Entries[key] = value;
        LastOptions[key] = options;
        return Task.CompletedTask;
    }

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions? options,
        IReadOnlyCollection<string> tags, CancellationToken cancellationToken = default)
    {
        Entries[key] = value;
        LastOptions[key] = options;
        Tags[key] = tags.ToArray();
        return Task.CompletedTask;
    }

    public Task<long> EvictByTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        long removed = 0;
        foreach (var (key, tags) in Tags.ToArray())
            if (tags.Contains(tag) && Entries.TryRemove(key, out _)) removed++;
        return Task.FromResult(removed);
    }

    public Task<bool> RefreshAsync(string key, CancellationToken cancellationToken = default)
        => Task.FromResult(Entries.ContainsKey(key));

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        Entries.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}
