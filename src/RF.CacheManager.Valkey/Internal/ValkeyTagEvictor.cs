using System.Threading;
using System.Threading.Tasks;
using RF.CacheManager.Valkey.Interfaces;

namespace RF.CacheManager.Valkey.Internal;

internal sealed class ValkeyTagEvictor(IValkeyEntryStore store) : IValkeyTagEvictor
{
    public Task<long> EvictByTagAsync(string tag, CancellationToken cancellationToken = default)
        => store.EvictByTagAsync(tag, cancellationToken);
}
