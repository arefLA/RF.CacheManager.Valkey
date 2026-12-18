using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using RF.CacheManager.Valkey.Interfaces;
using RF.CacheManager.Valkey.Services;

namespace RF.CacheManager.Valkey.Tests.Fakers;

/// <summary>A decorator: wraps the default manager and counts calls. Valid as a CustomImplementation.</summary>
public sealed class FakeCustomCacheManager<TEntity>(ValkeyCacheManager<TEntity> inner) : IValkeyCacheManager<TEntity>
    where TEntity : class
{
    public static int Calls;

    public Task<TEntity?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Calls);
        return inner.GetAsync(key, cancellationToken);
    }

    public Task<TResult> GetOrSetAsync<TResult>(string key, Func<CancellationToken, Task<TResult>> factory,
        DistributedCacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        where TResult : TEntity?
    {
        Interlocked.Increment(ref Calls);
        return inner.GetOrSetAsync(key, factory, options, cancellationToken);
    }

    public Task SetAsync(string key, TEntity entity, DistributedCacheEntryOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Calls);
        return inner.SetAsync(key, entity, options, cancellationToken);
    }

    public Task SetAsync(string key, TEntity entity, IReadOnlyCollection<string> tags,
        DistributedCacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Calls);
        return inner.SetAsync(key, entity, tags, options, cancellationToken);
    }

    public Task<bool> RefreshAsync(string key, CancellationToken cancellationToken = default)
        => inner.RefreshAsync(key, cancellationToken);

    public Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
        => inner.RemoveAsync(key, cancellationToken);
}

/// <summary>Base for invalid custom implementations in tests: every member throws.</summary>
public abstract class UnusableManager<TEntity> : IValkeyCacheManager<TEntity> where TEntity : class
{
    public Task<TEntity?> GetAsync(string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<TResult> GetOrSetAsync<TResult>(string key, Func<CancellationToken, Task<TResult>> factory,
        DistributedCacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        where TResult : TEntity? => throw new NotSupportedException();

    public Task SetAsync(string key, TEntity entity, DistributedCacheEntryOptions? options = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task SetAsync(string key, TEntity entity, IReadOnlyCollection<string> tags,
        DistributedCacheEntryOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> RefreshAsync(string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>A manager for one type: the BUG-6 case. Not valid as a CustomImplementation.</summary>
public sealed class ClosedPersonCache : UnusableManager<Person>;

/// <summary>Open generic, but implements the interface for Person, not for T.</summary>
public sealed class WrongArgumentCache<T> : UnusableManager<Person> where T : class;

public abstract class AbstractCache<T> : UnusableManager<T> where T : class;
