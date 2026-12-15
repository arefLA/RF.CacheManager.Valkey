using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;

namespace RF.CacheManager.Valkey.Interfaces;

/// <summary>
/// A typed cache for <typeparamref name="TEntity"/> values stored in Valkey. All methods are async,
/// because the Valkey.Glide client has no synchronous API.
/// </summary>
/// <typeparam name="TEntity">The type of value stored.</typeparam>
public interface IValkeyCacheManager<TEntity> where TEntity : class
{
    /// <summary>Gets the entity with the given key.</summary>
    /// <param name="key">A string identifying the requested entity.</param>
    /// <param name="cancellationToken">Optional. Cancels the wait for the operation.</param>
    /// <returns>The entity, or null when it is not cached, the key is null or whitespace, or the stored data cannot be read.</returns>
    /// <remarks>Stored data that cannot be read is reported through the logger and
    /// <see cref="ValkeyCacheManagerOptions.OnDeserializationError"/>, then treated as a miss.</remarks>
    Task<TEntity?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the entity with the given key, or creates it with <paramref name="factory"/> and stores it when it is not cached.
    /// </summary>
    /// <typeparam name="TResult"><typeparamref name="TEntity"/> or <c>TEntity?</c>, inferred from <paramref name="factory"/>.</typeparam>
    /// <param name="key">A string identifying the requested entity.</param>
    /// <param name="factory">Creates the entity on a cache miss. It is not called when a valid cached value exists.</param>
    /// <param name="options">Optional. Expiry for a new entry. The default options are used when null.</param>
    /// <param name="cancellationToken">Optional. Cancels the wait for the operation.</param>
    /// <exception cref="ArgumentException">The key is null or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The expiry options (given or default) are not valid, for example an absolute time in the past. Thrown on a cache miss, before <paramref name="factory"/> runs.</exception>
    /// <exception cref="InvalidOperationException">The cached value is a different type from <typeparamref name="TResult"/>, or <typeparamref name="TResult"/> would lose data when stored.</exception>
    /// <remarks>A null result from <paramref name="factory"/> is returned and not stored.</remarks>
    Task<TResult> GetOrSetAsync<TResult>(string key, Func<CancellationToken, Task<TResult>> factory,
        DistributedCacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        where TResult : TEntity?;

    /// <summary>Stores an entity with the default expiry options, if any were configured.</summary>
    /// <exception cref="ArgumentException">The key is null or whitespace.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="entity"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The default expiry options are not valid.</exception>
    Task SetAsync(string key, TEntity entity, CancellationToken cancellationToken = default);

    /// <summary>Stores an entity with the given expiry options.</summary>
    /// <exception cref="ArgumentException">The key is null or whitespace.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="entity"/> or <paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The expiry options are not valid, for example an absolute time in the past.</exception>
    Task SetAsync(string key, TEntity entity, DistributedCacheEntryOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>Moves the sliding expiry of an entry forward. Does nothing when the entry is missing or has no sliding expiry.</summary>
    /// <exception cref="ArgumentException">The key is null or whitespace.</exception>
    Task RefreshAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Like <see cref="RefreshAsync"/>, but returns false instead of throwing for a blank key, and false when the entry does not exist.</summary>
    Task<bool> TryRefreshAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Removes an entry. Does nothing when it does not exist.</summary>
    /// <exception cref="ArgumentException">The key is null or whitespace.</exception>
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Like <see cref="RemoveAsync"/>, but returns false instead of throwing for a blank key.</summary>
    Task<bool> TryRemoveAsync(string key, CancellationToken cancellationToken = default);
}
