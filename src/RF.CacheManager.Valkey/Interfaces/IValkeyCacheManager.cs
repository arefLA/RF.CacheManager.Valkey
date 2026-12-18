using System;
using System.Collections.Generic;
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
    /// <returns>The entity, or null when it is not cached or the stored data cannot be read.</returns>
    /// <exception cref="ArgumentException">The key is null, whitespace or reserved (starts with <c>__rf_tag__:</c>).</exception>
    /// <remarks>Stored data that cannot be read is reported through the logger and
    /// <see cref="ValkeyCacheManagerOptions.OnDeserializationError"/>, then treated as a miss.</remarks>
    /// <example>
    /// <code>
    /// var user = await cache.GetAsync("user:42", cancellationToken: ct);
    /// if (user is null) { /* not cached */ }
    /// </code>
    /// </example>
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
    /// <example>
    /// <code>
    /// var user = await cache.GetOrSetAsync("user:42", token =&gt; LoadUserAsync(42, token), cancellationToken: ct);
    /// </code>
    /// </example>
    Task<TResult> GetOrSetAsync<TResult>(string key, Func<CancellationToken, Task<TResult>> factory,
        DistributedCacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        where TResult : TEntity?;

    /// <summary>Stores an entity. Without <paramref name="options"/>, <see cref="ValkeyCacheManagerOptions.DefaultCacheOptions"/> are used.</summary>
    /// <param name="key">A string identifying the entity. Must not start with <c>__rf_tag__:</c>.</param>
    /// <param name="entity">The value to store.</param>
    /// <param name="options">Optional. Expiry for this entry. Null means the default options.</param>
    /// <param name="cancellationToken">Optional. Cancels the wait for the operation. Pass it by name: <c>cancellationToken: ct</c>.</param>
    /// <exception cref="ArgumentException">The key is null, whitespace or reserved.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="entity"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The expiry options are not valid, for example an absolute time in the past.</exception>
    /// <example>
    /// <code>
    /// await cache.SetAsync("user:42", user, new DistributedCacheEntryOptions
    /// {
    ///     AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5)
    /// }, ct);
    /// </code>
    /// </example>
    Task SetAsync(string key, TEntity entity, DistributedCacheEntryOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores an entity with tags. <see cref="IValkeyTagEvictor.EvictByTagAsync"/> later removes every entry that has a tag.
    /// </summary>
    /// <param name="key">A string identifying the entity. Must not start with <c>__rf_tag__:</c>.</param>
    /// <param name="entity">The value to store.</param>
    /// <param name="tags">The entry's tags. At most 32; each non-empty, at most 256 characters, no space at either end; case-sensitive. Duplicates are ignored.</param>
    /// <param name="options">Optional. Expiry for this entry. Null means the default options.</param>
    /// <param name="cancellationToken">Optional. Cancels the wait for the operation. Pass it by name: <c>cancellationToken: ct</c>.</param>
    /// <exception cref="ArgumentException">The key is blank or reserved, or a tag is not valid.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="entity"/> or <paramref name="tags"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The expiry options are not valid.</exception>
    /// <remarks>
    /// A tag's list can keep the name of an entry that has only a sliding expiry or none, until the tag is evicted or the entry is removed.
    /// It can also keep the name of an entry that was written again with other tags: removing the entry does not clean the old tag's list,
    /// so the name stays until that tag is evicted (or, if the earlier write had an absolute expiry, until time prunes it).
    /// </remarks>
    /// <example>
    /// <code>
    /// await cache.SetAsync("user:42", user, ["tenant:7"], cancellationToken: ct);
    /// // Later: await evictor.EvictByTagAsync("tenant:7", ct);
    /// </code>
    /// </example>
    Task SetAsync(string key, TEntity entity, IReadOnlyCollection<string> tags,
        DistributedCacheEntryOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Moves the sliding expiry of an entry forward.</summary>
    /// <returns>True when the entry exists (its sliding expiry is moved if it has one); false when it is missing, expired or cannot be read.</returns>
    /// <exception cref="ArgumentException">The key is null, whitespace or reserved (starts with <c>__rf_tag__:</c>).</exception>
    /// <example>
    /// <code>
    /// var exists = await cache.RefreshAsync("user:42", ct);
    /// </code>
    /// </example>
    Task<bool> RefreshAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Removes an entry.</summary>
    /// <returns>True when an entry was removed; false when there was none.</returns>
    /// <exception cref="ArgumentException">The key is null, whitespace or reserved (starts with <c>__rf_tag__:</c>).</exception>
    /// <example>
    /// <code>
    /// var removed = await cache.RemoveAsync("user:42", ct);
    /// </code>
    /// </example>
    Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default);
}
