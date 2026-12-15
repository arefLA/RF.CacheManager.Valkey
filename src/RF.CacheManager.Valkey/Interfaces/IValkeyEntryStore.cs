using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;

namespace RF.CacheManager.Valkey.Interfaces;

/// <summary>
/// The storage layer under <see cref="Services.ValkeyCacheManager{TEntity}"/>: raw bytes in, raw bytes out,
/// with expiry handled. Registered by <c>AddValkeyCacheManager</c>.
/// </summary>
public interface IValkeyEntryStore
{
    /// <summary>Gets the stored bytes, or null if there is no entry (or it has passed its absolute expiry). Moves a sliding expiry forward.</summary>
    Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Replaces the whole entry. <paramref name="options"/> null means no expiry.</summary>
    Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions? options,
        CancellationToken cancellationToken = default);

    /// <summary>Moves a sliding expiry forward without reading the value. Returns false if the entry does not exist.</summary>
    Task<bool> RefreshAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Removes the entry.</summary>
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}
