using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;

namespace RF.CacheManager.Valkey.Interfaces;

/// <summary>
/// Advanced. Most apps should use <see cref="IValkeyCacheManager{TEntity}"/> instead.
/// The storage layer under <see cref="Services.ValkeyCacheManager{TEntity}"/>: raw bytes in, raw bytes out,
/// with expiry handled. Registered by <c>AddValkeyCacheManager</c>.
/// </summary>
public interface IValkeyEntryStore
{
    /// <summary>Gets the stored bytes, or null if there is no entry (or it has passed its absolute expiry). Moves a sliding expiry forward.</summary>
    Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Replaces the whole entry. <paramref name="options"/> null means no expiry.</summary>
    Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>Replaces the whole entry and records its tags, so <see cref="EvictByTagAsync"/> can find it. An empty list is the same as no tags.</summary>
    /// <exception cref="ArgumentException">A tag is not valid, or there are more than 32.</exception>
    Task SetAsync(string key, byte[] value, IReadOnlyCollection<string> tags,
        DistributedCacheEntryOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes every entry that carries <paramref name="tag"/>, whatever its type, and returns how many were removed.
    /// Not atomic: an entry written while this runs may or may not be removed.
    /// </summary>
    /// <exception cref="ArgumentException">The tag is not valid.</exception>
    Task<long> EvictByTagAsync(string tag, CancellationToken cancellationToken = default);

    /// <summary>Moves a sliding expiry forward without reading the value. Returns false if the entry does not exist.</summary>
    Task<bool> RefreshAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Removes the entry. Returns true when an entry was removed, false when there was none.</summary>
    Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default);
}
