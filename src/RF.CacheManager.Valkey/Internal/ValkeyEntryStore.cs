using System;
using System.Collections.Generic;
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
/// <c>tags</c> (a JSON array of the entry's tags, empty when it has none). The real key expiry is always the time left.
/// </summary>
internal sealed class ValkeyEntryStore(
    ValkeyConnection connection, string? instanceName, ILogger<ValkeyEntryStore>? logger = null,
    Action<string, Exception>? onCorruptData = null) : IValkeyEntryStore
{
    internal const string DataField = "data";
    internal const string AbsoluteField = "absexp";
    internal const string SlidingField = "sldexp";
    internal const string TagsField = "tags";

    private static readonly ValkeyValue[] ReadFields = [DataField, AbsoluteField, SlidingField];
    private static readonly ValkeyValue[] ExpiryFields = [AbsoluteField, SlidingField];

    private const int EvictPageSize = 500;

    // Tag lists get an expiry like any key. An entry with no absolute limit can live forever (sliding reads keep it alive),
    // so its list gets a time too far away to matter. One rule then covers every case.
    private static readonly TimeSpan PermanentListTtl = TimeSpan.FromDays(365 * 50);

    // A name is pruned from a tag list once its entry's absolute expiry is this far in the past. The margin covers clocks that
    // differ between app instances and the server, so a live entry never loses its name.
    internal TimeSpan PruneMargin { get; set; } = TimeSpan.FromSeconds(60); // settable for tests only

    // Score of a name whose entry has no absolute expiry (sliding only, or none): it is never pruned by time. A big finite
    // number, not +inf: Glide 1.2.0 could not read "inf" back from a scan (not re-checked on 1.3.0). Later than any date a DateTimeOffset can hold.
    internal const double NoExpiryScore = 1e15;

    private readonly string _prefix = instanceName ?? string.Empty;

    // Test hooks: run after the names are added (step 1) and after the entry is written (step 2) of a tagged write.
    internal Func<Task>? AfterNamesAdded { get; set; }
    internal Func<Task>? AfterEntryWritten { get; set; }

    // 1 once the server has refused scripts. Stays set until the app restarts.
    private int _scriptsBlocked;

    internal string KeyFor(string key) => _prefix + key;

    public async Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);
        TagKeys.ThrowIfReserved(key); // a tag list, never an entry

        var db = await connection.GetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        var valkeyKey = new ValkeyKey(KeyFor(key));
        var values = await db.HashGetAsync(valkeyKey, ReadFields).WaitAsync(cancellationToken).ConfigureAwait(false);

        if (values.Length < 3 || values[0].IsNull) return null;

        var now = DateTimeOffset.UtcNow;
        if (!TryReadExpiry(key, values[1], values[2], out var absolute, out var sliding)) return null;
        if (EntryExpiry.IsExpired(absolute, now)) return null;

        if (sliding != EntryExpiry.None)
            await SlideAsync(db, valkeyKey, absolute, sliding, values[1], values[2], now, cancellationToken)
                .ConfigureAwait(false);

        return (byte[]?)values[0];
    }

    public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);
        TagKeys.ThrowIfReserved(key);
        ArgumentNullException.ThrowIfNull(value);

        var (absolute, sliding, ttl) = EntryExpiry.ForWrite(options, DateTimeOffset.UtcNow);
        await WriteAsync(KeyFor(key), value, absolute, sliding, ttl, tags: string.Empty, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the entry and its tags. The entry must never exist without its names in the tag lists, so: add the names,
    /// write the entry, add the names again (an evict may have removed one in between). There is no undo if the write fails:
    /// a leftover name is harmless, and for an entry that already had the tag it is still needed.
    /// </summary>
    public async Task SetAsync(string key, byte[] value, IReadOnlyCollection<string> tags,
        DistributedCacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);
        TagKeys.ThrowIfReserved(key);
        ArgumentNullException.ThrowIfNull(value);
        var tagList = TagKeys.Validate(tags);

        var now = DateTimeOffset.UtcNow;
        var (absolute, sliding, ttl) = EntryExpiry.ForWrite(options, now);
        var fullKey = KeyFor(key);

        if (tagList.Length == 0)
        {
            await WriteAsync(fullKey, value, absolute, sliding, ttl, tags: string.Empty, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        // Only the absolute limit is a safe bound: sliding reads can keep the entry alive past its first expiry time.
        var listTtl = EntryExpiry.TimeLeft(absolute, EntryExpiry.None, now) ?? PermanentListTtl;
        var score = ScoreFor(absolute);
        var db = await connection.GetDatabaseAsync(cancellationToken).ConfigureAwait(false);

        await AddNamesAsync(db, fullKey, tagList, listTtl, score, cancellationToken).ConfigureAwait(false);
        if (AfterNamesAdded is { } afterNames) await afterNames().ConfigureAwait(false);

        await WriteAsync(fullKey, value, absolute, sliding, ttl, TagKeys.Serialize(tagList), cancellationToken)
            .ConfigureAwait(false);
        if (AfterEntryWritten is { } afterWrite) await afterWrite().ConfigureAwait(false);

        await AddNamesAsync(db, fullKey, tagList, listTtl, score, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The sorted-set score of a name: the entry's absolute expiry in Unix milliseconds, or <see cref="NoExpiryScore"/> when it has none.</summary>
    private static double ScoreFor(long absoluteTicks)
        => absoluteTicks == EntryExpiry.None
            ? NoExpiryScore
            : new DateTimeOffset(absoluteTicks, TimeSpan.Zero).ToUnixTimeMilliseconds();

    /// <summary>
    /// Adds the entry key to each tag list (a sorted set: score = the entry's absolute expiry) and drops the names whose entry
    /// expired more than <see cref="PruneMargin"/> ago. GT keeps a score from going down when two writers race, so a name is
    /// pruned late at worst, never early. Gives the list an expiry that never gets shorter. One transaction per list,
    /// and each list is one key, so this is safe in a cluster. NX sets the expiry on a new list; GT extends an existing one only
    /// when the new time is later (GT alone does nothing on a key that has no expiry).
    /// </summary>
    private async Task AddNamesAsync(IDatabase db, string fullKey, string[] tags, TimeSpan listTtl, double score,
        CancellationToken cancellationToken)
    {
        await Task.WhenAll(tags.Select(tag => AddNameAsync(db, ListKey(tag), fullKey, listTtl, score, cancellationToken)))
            .ConfigureAwait(false);
    }

    private async Task AddNameAsync(IDatabase db, ValkeyKey list, string fullKey, TimeSpan listTtl, double score,
        CancellationToken cancellationToken)
    {
        var pruneBefore = (DateTimeOffset.UtcNow - PruneMargin).ToUnixTimeMilliseconds();
        var transaction = db.CreateTransaction();
        var commands = new Task[]
        {
            transaction.SortedSetAddAsync(list, fullKey, score, SortedSetWhen.GreaterThan),
            transaction.SortedSetRemoveRangeByScoreAsync(list, double.NegativeInfinity, pruneBefore),
            transaction.KeyExpireAsync(list, listTtl, ExpireWhen.HasNoExpiry),
            transaction.KeyExpireAsync(list, listTtl, ExpireWhen.GreaterThanCurrentExpiry)
        };

        var committed = await transaction.ExecuteAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        await Task.WhenAll(commands).ConfigureAwait(false);

        if (!committed)
            throw new InvalidOperationException($"Valkey did not commit the tag list update for '{list}'. Check that the server is reachable, is not read-only and has memory left, then try again.");
    }

    private ValkeyKey ListKey(string tag) => new(TagKeys.ListKey(_prefix, tag));

    public async Task<long> EvictByTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        TagKeys.ValidateTag(tag);

        var db = await connection.GetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        var list = ListKey(tag);
        long removed = 0;

        var page = new List<string>(EvictPageSize);
        await foreach (var entry in db.SortedSetScanAsync(list, ValkeyValue.Null, EvictPageSize)
                           .WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            page.Add((string)entry.Element!);
            if (page.Count < EvictPageSize) continue;

            removed += await EvictPageAsync(db, list, tag, page, cancellationToken).ConfigureAwait(false);
            page.Clear();
        }

        if (page.Count > 0)
            removed += await EvictPageAsync(db, list, tag, page, cancellationToken).ConfigureAwait(false);

        return removed;
    }

    /// <summary>
    /// Every command names one key. Deletes the entries that still carry the tag, then takes every name off the list and
    /// puts back the ones whose entry carries the tag again (a writer was faster than this loop).
    /// </summary>
    private static async Task<long> EvictPageAsync(IDatabase db, ValkeyKey list, string tag, List<string> names,
        CancellationToken cancellationToken)
    {
        var carrying = await CarryingAsync(db, tag, names, cancellationToken).ConfigureAwait(false);

        var deleted = await Task.WhenAll(carrying.Select(name => db.KeyDeleteAsync(new ValkeyKey(name))))
            .WaitAsync(cancellationToken).ConfigureAwait(false);

        await Task.WhenAll(names.Select(name => db.SortedSetRemoveAsync(list, name)))
            .WaitAsync(cancellationToken).ConfigureAwait(false);

        var back = await CarryingAsync(db, tag, names, cancellationToken).ConfigureAwait(false);
        if (back.Count > 0)
            await Task.WhenAll(back.Select(name => db.SortedSetAddAsync(list, name, NoExpiryScore, SortedSetWhen.GreaterThan)))
                .WaitAsync(cancellationToken).ConfigureAwait(false);

        return deleted.Count(d => d);
    }

    private static async Task<List<string>> CarryingAsync(IDatabase db, string tag, List<string> names,
        CancellationToken cancellationToken)
    {
        var fields = await Task.WhenAll(names.Select(name => db.HashGetAsync(new ValkeyKey(name), TagsField)))
            .WaitAsync(cancellationToken).ConfigureAwait(false);

        var carrying = new List<string>();
        for (var i = 0; i < names.Count; i++)
            if (TagKeys.Contains(fields[i], tag)) carrying.Add(names[i]);
        return carrying;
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
            throw new InvalidOperationException($"Valkey did not commit the write for key '{fullKey}'. Check that the server is reachable, is not read-only and has memory left, then try again.");
    }

    public async Task<bool> RefreshAsync(string key, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);
        TagKeys.ThrowIfReserved(key);

        var db = await connection.GetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        var valkeyKey = new ValkeyKey(KeyFor(key));
        var values = await db.HashGetAsync(valkeyKey, ExpiryFields).WaitAsync(cancellationToken).ConfigureAwait(false);

        // Every entry has both fields, so both missing means the key is gone.
        if (values.Length < 2 || (values[0].IsNull && values[1].IsNull)) return false;

        var now = DateTimeOffset.UtcNow;
        if (!TryReadExpiry(key, values[0], values[1], out var absolute, out var sliding)) return false;
        if (EntryExpiry.IsExpired(absolute, now)) return false;

        return sliding == EntryExpiry.None ||
               await SlideAsync(db, valkeyKey, absolute, sliding, values[0], values[1], now, cancellationToken)
                   .ConfigureAwait(false);
    }

    public async Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);
        TagKeys.ThrowIfReserved(key);

        var db = await connection.GetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        var fullKey = KeyFor(key);
        var valkeyKey = new ValkeyKey(fullKey);

        // Read the tags and delete in one transaction on one key: still a single round trip, as before tags existed.
        var transaction = db.CreateTransaction();
        var read = transaction.HashGetAsync(valkeyKey, TagsField);
        var delete = transaction.KeyDeleteAsync(valkeyKey);

        var committed = await transaction.ExecuteAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        if (!committed)
            throw new InvalidOperationException($"Valkey did not commit the remove for key '{fullKey}'. Check that the server is reachable, is not read-only and has memory left, then try again.");
        var deleted = await delete.ConfigureAwait(false);

        var tags = await ReadTagsAsync(read).ConfigureAwait(false);

        // Anything missed here is cleaned by the next evict, which checks each name against the entry.
        if (tags.Length > 0)
            await Task.WhenAll(tags.Select(tag => db.SortedSetRemoveAsync(ListKey(tag), fullKey)))
                .WaitAsync(cancellationToken).ConfigureAwait(false);

        return deleted;
    }

    private static async Task<string[]> ReadTagsAsync(Task<ValkeyValue> read)
    {
        try
        {
            return TagKeys.Parse(await read.ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Not a hash (data from another writer): it was removed anyway; there are no names to clean.
            return [];
        }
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
        if (v[1] or '') == ARGV[1] and (v[2] or '') == ARGV[2] then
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
                        [NullToEmpty(rawAbsolute), NullToEmpty(rawSliding), milliseconds.ToString(CultureInfo.InvariantCulture)])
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
           // Glide 1.2.0 and 1.3.0 word an ACL refusal as "PermissionDenied: User x has no permissions to run the 'evalsha' command".
           (exception.Message.Contains("NOPERM", StringComparison.OrdinalIgnoreCase) ||
            exception.Message.Contains("PermissionDenied", StringComparison.OrdinalIgnoreCase) ||
            // A command inside the script (HMGET, PEXPIRE, EXISTS) refused by the user's ACL.
            exception.Message.Contains("ACL failure in script", StringComparison.OrdinalIgnoreCase) ||
            exception.Message.Contains("unknown command", StringComparison.OrdinalIgnoreCase));

    // A missing field is sent as an empty string, which the script treats the same as a missing field.
    private static ValkeyValue NullToEmpty(ValkeyValue value) => value.IsNull ? string.Empty : value;

    /// <summary>
    /// Reads the two expiry fields. A missing field means "none". A field that is present but not a number means the
    /// entry is corrupt: this returns false (the caller treats it as a miss) after logging and calling the callback.
    /// </summary>
    internal bool TryReadExpiry(string key, ValkeyValue rawAbsolute, ValkeyValue rawSliding,
        out long absolute, out long sliding)
    {
        sliding = EntryExpiry.None;
        if (!TryReadTicks(rawAbsolute, out absolute))
        {
            ReportCorruptField(key, AbsoluteField);
            return false;
        }

        if (!TryReadTicks(rawSliding, out sliding))
        {
            ReportCorruptField(key, SlidingField);
            return false;
        }

        return true;
    }

    private static bool TryReadTicks(ValkeyValue value, out long ticks)
    {
        ticks = EntryExpiry.None;
        return value.IsNull || value.TryParse(out ticks);
    }

    private void ReportCorruptField(string key, string field)
    {
        // Neither the log nor the exception holds the stored value.
        logger?.LogWarning(
            "The '{Field}' expiry field of key '{Key}' is not a number, so the entry was treated as a miss.", field, key);

        if (onCorruptData is null) return;

        try
        {
            onCorruptData(key, new FormatException($"The '{field}' expiry field is not a number."));
        }
        catch (Exception callbackException)
        {
            logger?.LogError(callbackException,
                "OnDeserializationError threw for key '{Key}'. The read still returned a miss.", key);
        }
    }
}
