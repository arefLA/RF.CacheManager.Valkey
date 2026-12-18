using System.Threading;
using System.Threading.Tasks;

namespace RF.CacheManager.Valkey.Interfaces;

/// <summary>
/// Removes every entry that carries a tag. Entries get their tags from
/// <see cref="IValkeyCacheManager{TEntity}.SetAsync(string, TEntity, System.Collections.Generic.IReadOnlyCollection{string}, Microsoft.Extensions.Caching.Distributed.DistributedCacheEntryOptions?, CancellationToken)"/>.
/// Registered by <c>AddValkeyCacheManager</c>.
/// </summary>
public interface IValkeyTagEvictor
{
    /// <summary>
    /// Removes every entry that carries <paramref name="tag"/>, <b>of any type</b>, and returns how many were removed.
    /// Not atomic: an entry written while this runs may or may not be removed.
    /// </summary>
    /// <param name="tag">The tag to evict.</param>
    /// <param name="cancellationToken">Optional. Cancels the wait for the operation.</param>
    /// <exception cref="System.ArgumentException">The tag is not valid.</exception>
    /// <example>
    /// <code>
    /// var removed = await evictor.EvictByTagAsync("tenant:7", ct);
    /// </code>
    /// </example>
    Task<long> EvictByTagAsync(string tag, CancellationToken cancellationToken = default);
}
