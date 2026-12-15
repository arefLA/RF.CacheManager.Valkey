using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using RF.CacheManager.Valkey.Interfaces;
using Valkey.Glide;

namespace RF.CacheManager.Valkey.Internal;

/// <summary>
/// Stores each entry as one Valkey hash: <c>data</c>, <c>absexp</c>, <c>sldexp</c> (Microsoft's field names) and
/// <c>tags</c> (empty here; filled by tag eviction). The real key expiry is always the time left.
/// </summary>
internal sealed class ValkeyEntryStore(
    ValkeyConnection connection, string? instanceName, ILogger<ValkeyEntryStore>? logger = null) : IValkeyEntryStore
{
    internal const string DataField = "data";
    internal const string AbsoluteField = "absexp";
    internal const string SlidingField = "sldexp";
    internal const string TagsField = "tags";

    private static readonly ValkeyValue[] ReadFields = [DataField, AbsoluteField, SlidingField];
    private static readonly ValkeyValue[] ExpiryFields = [AbsoluteField, SlidingField];

    private readonly string _prefix = instanceName ?? string.Empty;

    // 1 once the server has refused scripts. Stays set until the app restarts.
    private int _scriptsBlocked;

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
            await SlideAsync(db, valkeyKey, absolute, sliding, values[1], values[2], now, cancellationToken)
                .ConfigureAwait(false);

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
               await SlideAsync(db, valkeyKey, absolute, sliding, values[0], values[1], now, cancellationToken)
                   .ConfigureAwait(false);
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);

        var db = await connection.GetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        await db.KeyDeleteAsync(new ValkeyKey(KeyFor(key))).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets the new expiry only if the entry still has the expiry fields that were read (compared as text, because
    /// ticks are too big for Lua numbers). If another caller replaced the entry in between, the new entry keeps its own expiry.
    /// Returns 1 when the key exists (expiry set, or left alone because the entry changed), 0 when it is gone.
    /// The script text is passed on every call; Glide may send it to the server by its hash (the server was seen receiving EVALSHA).
    /// </summary>
    private const string SlideScript =
        """
        local v = redis.call('HMGET', KEYS[1], 'absexp', 'sldexp')
        if v[1] == ARGV[1] and v[2] == ARGV[2] then
          return redis.call('PEXPIRE', KEYS[1], ARGV[3])
        end
        return redis.call('EXISTS', KEYS[1])
        """;

    internal async Task<bool> SlideAsync(IDatabase db, ValkeyKey key, long absolute, long sliding,
        ValkeyValue rawAbsolute, ValkeyValue rawSliding, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var ttl = EntryExpiry.TimeLeft(absolute, sliding, now) ?? TimeSpan.FromMilliseconds(1);

        if (Volatile.Read(ref _scriptsBlocked) == 0)
        {
            var milliseconds = (long)Math.Ceiling(ttl.TotalMilliseconds);
            try
            {
                // 0 means the key expired just now: harmless, the next read is a miss.
                var result = await db.ScriptEvaluateAsync(SlideScript, [key],
                        [rawAbsolute, rawSliding, milliseconds.ToString(CultureInfo.InvariantCulture)])
                    .WaitAsync(cancellationToken).ConfigureAwait(false);
                return (long)result == 1;
            }
            catch (Exception exception) when (IsScriptingBlocked(exception))
            {
                MarkScriptsBlocked();
            }
        }

        // Scripts are blocked: plain expire. An overwrite between the read and this call can keep the old expiry.
        // False means the key expired just now: harmless, the next read is a miss.
        return await db.KeyExpireAsync(key, ttl).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void MarkScriptsBlocked()
    {
        // Only the first caller logs, even when several reads fail at the same time.
        if (Interlocked.Exchange(ref _scriptsBlocked, 1) == 0)
            logger?.LogWarning(
                "The Valkey server does not allow scripts (EVAL). Sliding expiry now uses a plain expire, so an overwrite " +
                "that happens during a read can keep the old entry's expiry. This stays in effect until the app restarts.");
    }

    /// <summary>True when the server refused the script itself (no permission, or the command is off), not for timeouts or lost connections.</summary>
    internal static bool IsScriptingBlocked(Exception exception)
        => exception is not (OperationCanceledException or TimeoutException) &&
           // Glide 1.2.0 words an ACL refusal as "PermissionDenied: User x has no permissions to run the 'evalsha' command".
           (exception.Message.Contains("NOPERM", StringComparison.OrdinalIgnoreCase) ||
            exception.Message.Contains("PermissionDenied", StringComparison.OrdinalIgnoreCase) ||
            // A command inside the script (HMGET, PEXPIRE, EXISTS) refused by the user's ACL.
            exception.Message.Contains("ACL failure in script", StringComparison.OrdinalIgnoreCase) ||
            exception.Message.Contains("unknown command", StringComparison.OrdinalIgnoreCase));

    private static long ReadTicks(ValkeyValue value)
        => !value.IsNull && value.TryParse(out long ticks) ? ticks : EntryExpiry.None;
}
