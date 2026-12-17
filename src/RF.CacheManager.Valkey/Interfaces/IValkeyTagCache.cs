using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;

namespace RF.CacheManager.Valkey.Interfaces;

/// <summary>
/// Tagged entries: save an entry with tags, then remove every entry with a tag in one call.
/// Registered by <c>AddValkeyCacheManager</c>.
/// </summary>
/// <typeparam name="TEntity">The type of value stored by <see cref="SetAsync"/>.</typeparam>
/// <remarks>
/// Eviction is not atomic, and it reaches entries of every type. A decorator set through
/// <see cref="ValkeyCacheManagerOptions.CustomImplementation"/> wraps <see cref="IValkeyCacheManager{TEntity}"/> only, so it does not see these calls.
/// A tag's list can keep the name of an entry that has only a sliding expiry or none, until the tag is evicted or the entry is removed.
/// It can also keep the name of an entry that was written again with other tags: removing the entry does not clean the old tag's list,
/// so the name stays until that tag is evicted (or, if the earlier write had an absolute expiry, until time prunes it).
/// </remarks>
public interface IValkeyTagCache<TEntity> where TEntity : class
{
    /// <summary>Stores an entity and its tags.</summary>
    /// <param name="key">A string identifying the entity. Must not start with <c>__rf_tag__:</c>.</param>
    /// <param name="entity">The value to store.</param>
    /// <param name="options">Expiry. <see cref="ValkeyCacheManagerOptions.DefaultCacheOptions"/> are used when null.</param>
    /// <param name="tags">The entry's tags. At most 32; each non-empty, at most 256 characters, no space at either end; case-sensitive. Duplicates are ignored.</param>
    /// <param name="cancellationToken">Optional. Cancels the wait for the operation.</param>
    /// <exception cref="ArgumentException">The key is blank or reserved, or a tag is not valid.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="entity"/> or <paramref name="tags"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The expiry options are not valid.</exception>
    Task SetAsync(string key, TEntity entity, DistributedCacheEntryOptions? options,
        IReadOnlyCollection<string> tags, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes every entry that carries <paramref name="tag"/>, <b>of any type</b>, and returns how many were removed.
    /// Not atomic: an entry written while this runs may or may not be removed.
    /// </summary>
    /// <exception cref="ArgumentException">The tag is not valid.</exception>
    Task<long> EvictByTagAsync(string tag, CancellationToken cancellationToken = default);
}
