using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using RF.CacheManager.Valkey.Interfaces;
using Valkey.Glide;

namespace RF.CacheManager.Valkey.Internal;

/// <summary>
/// Stores each entry as one Valkey hash: <c>data</c>, <c>absexp</c>, <c>sldexp</c> (Microsoft's field names) and
/// <c>tags</c> (empty here; filled by tag eviction). The real key expiry is always the time left.
/// </summary>
internal sealed class ValkeyEntryStore(ValkeyConnection connection, string? instanceName) : IValkeyEntryStore
{
    internal const string DataField = "data";
    internal const string AbsoluteField = "absexp";
    internal const string SlidingField = "sldexp";
    internal const string TagsField = "tags";

    private static readonly ValkeyValue[] ReadFields = [DataField, AbsoluteField, SlidingField];
    private static readonly ValkeyValue[] ExpiryFields = [AbsoluteField, SlidingField];

    private readonly string _prefix = instanceName ?? string.Empty;

    internal string KeyFor(string key) => _prefix + key;

    public async Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);

        var db = await connection.GetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        var valkeyKey = new ValkeyKey(KeyFor(key));
        var values = await db.HashGetAsync(valkeyKey, ReadFields).WaitAsync(cancellationToken).ConfigureAwait(false);

        if (values.Length < 3 || values[0].IsNull) return null;

        var now = DateTimeOffset.UtcNow;
        var absolute = ReadTicks(values[1]);
        var sliding = ReadTicks(values[2]);
        if (EntryExpiry.IsExpired(absolute, now)) return null;

        if (sliding != EntryExpiry.None)
            await SlideAsync(db, valkeyKey, absolute, sliding, now, cancellationToken).ConfigureAwait(false);

        return (byte[]?)values[0];
    }

    public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions? options,
        CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        var (absolute, sliding, ttl) = EntryExpiry.ForWrite(options, DateTimeOffset.UtcNow);
        await WriteAsync(KeyFor(key), value, absolute, sliding, ttl, tags: string.Empty, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The one write path: replaces the whole hash and sets the expiry in a single transaction on one key.</summary>
    internal async Task WriteAsync(string fullKey, byte[] value, long absolute, long sliding, TimeSpan? ttl,
        string tags, CancellationToken cancellationToken)
    {
        var db = await connection.GetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        var valkeyKey = new ValkeyKey(fullKey);

        var transaction = db.CreateTransaction();
        var commands = new Task[]
        {
            transaction.KeyDeleteAsync(valkeyKey),
            transaction.HashSetAsync(valkeyKey,
            [
                new HashEntry(DataField, value),
                new HashEntry(AbsoluteField, absolute),
                new HashEntry(SlidingField, sliding),
                new HashEntry(TagsField, tags)
            ]),
            ttl is { } keep ? transaction.KeyExpireAsync(valkeyKey, keep) : Task.CompletedTask
        };

        var committed = await transaction.ExecuteAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        await Task.WhenAll(commands).ConfigureAwait(false);

        if (!committed)
            throw new InvalidOperationException($"Valkey did not commit the write for key '{fullKey}'.");
    }

    public async Task<bool> RefreshAsync(string key, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);

        var db = await connection.GetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        var valkeyKey = new ValkeyKey(KeyFor(key));
        var values = await db.HashGetAsync(valkeyKey, ExpiryFields).WaitAsync(cancellationToken).ConfigureAwait(false);

        // Every entry has both fields, so both missing means the key is gone.
        if (values.Length < 2 || (values[0].IsNull && values[1].IsNull)) return false;

        var now = DateTimeOffset.UtcNow;
        var absolute = ReadTicks(values[0]);
        var sliding = ReadTicks(values[1]);
        if (EntryExpiry.IsExpired(absolute, now)) return false;

        return sliding == EntryExpiry.None ||
               await SlideAsync(db, valkeyKey, absolute, sliding, now, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);

        var db = await connection.GetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        await db.KeyDeleteAsync(new ValkeyKey(KeyFor(key))).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> SlideAsync(IDatabase db, ValkeyKey key, long absolute, long sliding,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var ttl = EntryExpiry.TimeLeft(absolute, sliding, now);
        // False means the key expired just now: harmless, the next read is a miss.
        return await db.KeyExpireAsync(key, ttl).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static long ReadTicks(ValkeyValue value)
        => !value.IsNull && value.TryParse(out long ticks) ? ticks : EntryExpiry.None;
}
