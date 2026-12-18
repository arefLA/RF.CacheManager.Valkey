# RF.CacheManager.Valkey

A typed Valkey cache for .NET, built on the official [`Valkey.Glide`](https://github.com/valkey-io/valkey-glide-csharp) client. It is the Valkey sibling of [CacheManager.Redis](https://github.com/arefLA/CacheManager.Redis).

> Work in progress. Nothing is released yet.

- Targets `net8.0` and `net10.0`.
- **Async only.** Glide has no synchronous API, so there is no `Get`, `Set`, `Remove` without `Async`.
- Values are stored as JSON (`System.Text.Json`). To change how, set `options.SerializerOptions`. `System.Text.Json` locks those options the first time they are used, so set everything (converters, naming policy) before the first cache call.
- Tested against Valkey 8, including TLS and a three-node cluster (give one node's address; tag eviction works across slots). Replicas and failover are not tested. Alpine (musl) Linux is not supported: the Glide package ships no native library for it.

## Setup

```csharp
builder.Services.AddValkeyCacheManager("localhost:6379", options =>
{
    options.InstanceName = "myapp:";                       // prefix for every key
    options.DefaultCacheOptions = new DistributedCacheEntryOptions
    {
        SlidingExpiration = TimeSpan.FromMinutes(20)
    };
});
```

Then inject `IValkeyCacheManager<T>`:

```csharp
public class UserService(IValkeyCacheManager<User> cache)
{
    public Task<User> GetAsync(int id, CancellationToken ct) =>
        cache.GetOrSetAsync($"user:{id}", token => LoadUserAsync(id, token), cancellationToken: ct);
}
```

| Method | Does |
|---|---|
| `GetAsync(key)` | The value, or `null` on a miss |
| `GetOrSetAsync(key, factory, options?)` | Returns the cached value, or calls `factory` and stores the result. A `null` result is not stored |
| `SetAsync(key, value, options?)` | Stores a value. Without `options` (or with `null`), `DefaultCacheOptions` apply |
| `SetAsync(key, value, tags, options?)` | Stores a value with tags (see Tag eviction) |
| `RefreshAsync(key)` | Moves the sliding expiry forward. Returns `true` if the entry exists, `false` if it is missing, expired or cannot be read |
| `RemoveAsync(key)` | Removes the entry. Returns `true` if one was removed, `false` if there was none |

Pass the cancellation token by name: `SetAsync(key, value, cancellationToken: ct)`. The third positional argument is `options` (or `tags`), not a token. Writing `SetAsync(key, value, null)` with a literal `null` does not compile (it fits both overloads): write `options: null`, or leave it out.

A `null` value makes `SetAsync` throw `ArgumentNullException`. Invalid expiry options (for example an absolute time in the past) make `SetAsync` throw `ArgumentOutOfRangeException`; `GetOrSetAsync` throws it on a miss before it calls `factory`.

A blank or null key makes every method throw (`ArgumentException`, or `ArgumentNullException` for `null`), `GetAsync` included. Check user input before it becomes a key.

## Using this package with AI tools

- The package ships its XML docs. Each method you call has a short code example, so editors and AI tools show it as you type.
- [`llms.txt`](https://github.com/arefLA/RF.CacheManager.Valkey/blob/main/llms.txt) is a short guide: setup, methods and rules. Give its link to your AI tool.
- Error messages say how to fix the problem, for example what a valid expiry looks like.

## Expiry

Entries use `DistributedCacheEntryOptions`: `AbsoluteExpiration`, `AbsoluteExpirationRelativeToNow`, `SlidingExpiration`. A sliding window is cut short by the absolute limit. Valkey removes the entry itself when time is up.

Sliding expiry works best when the server allows Lua scripts (`EVAL`). Each sliding read then runs a small script that moves the expiry only if the entry was not replaced in the meantime. If the server or user does not allow scripts, the package logs one warning and uses a plain `PEXPIRE` instead. In that case an overwrite that happens during a read can keep the old entry's expiry. Once the fallback starts, it stays until the app restarts, even if scripts are allowed later.

Each entry is a hash with the fields `data`, `absexp` and `sldexp`, the same storage format as Microsoft's Redis cache (`IDistributedCache`), which [CacheManager.Redis](https://github.com/arefLA/CacheManager.Redis) uses. This package reads what that cache wrote and writes what it can read. It adds one more field, `tags`.

Absolute limits that are combined with a sliding window are checked with the clock of your app server, so keep server clocks in sync.

## Tag eviction

Save entries with tags, then remove every entry with a tag in one call. Write with `IValkeyCacheManager<T>.SetAsync(key, value, tags, options?)` and evict with `IValkeyTagEvictor` (both registered by the same `AddValkeyCacheManager` call):

```csharp
public class UserCache(
    IValkeyCacheManager<UserProfile> profiles, IValkeyCacheManager<OrderList> orders, IValkeyTagEvictor evictor)
{
    public async Task SaveAsync(int id, UserProfile profile, OrderList list)
    {
        var options = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30) };
        await profiles.SetAsync($"user:{id}:profile", profile, tags: [$"user:{id}"], options: options);
        await orders.SetAsync($"user:{id}:orders", list, tags: [$"user:{id}", "orders"], options: options);
    }

    // Removes both entries above.
    public Task<long> ForgetAsync(int id) => evictor.EvictByTagAsync($"user:{id}");
}
```

- **Evicting a tag removes all entries with that tag, of any type.** In the example, evicting `user:1` removes the `OrderList` entry too. `IValkeyTagEvictor` has no type parameter for that reason.
- `EvictByTagAsync` returns how many entries it removed.
- **It is not atomic.** An entry written while an evict runs may or may not be removed. Entries are removed in pages, so a very large tag takes more than one round trip.
- A tag is a non-empty string of at most 256 characters, with no space at either end. An entry can have at most 32 tags. Tags are case-sensitive and belong to one `InstanceName`. A bad tag throws `ArgumentException` (`ArgumentNullException` for a null tag or tag list).
- Keys starting with `__rf_tag__:` are reserved (the tag lists are stored there). Every method throws `ArgumentException` for them.
- Writing an entry again without a tag, or with other tags, takes it out of the old tag's group.
- Each tag keeps a list of entry keys in Valkey (a sorted set, scored by the entry's absolute expiry). A list expires with its entries: when the entries have an absolute expiry, the list lives as long as the longest one; otherwise it lives about 50 years or until the tag is evicted. If the server uses a `volatile-*` memory policy it may drop a list under memory pressure, and that tag then misses some entries on eviction.
- **Lists can keep names of dead entries.** Each tagged write removes the names of entries whose absolute expiry passed more than a minute ago, with no extra Valkey call. Some names stay: names of entries that have only a sliding expiry or none, and names of entries first written with no expiry and later written again with an absolute expiry (the list keeps the higher score). They stay until you evict that tag or remove the entry. A name of an entry written again with other tags stays in the old tag's list in the same way if its earlier write had no absolute expiry; otherwise it is pruned by time. Removing the entry does not clean the old tag's list, only evicting that tag does. A busy tag of such entries grows until you evict it. Eviction cleans the list.
- A decorator set through `CustomImplementation` sees tagged writes (they are on `IValkeyCacheManager<T>`), but not eviction (`IValkeyTagEvictor`).
- `HybridCache` also has tags, but its in-memory copies on other app instances are not cleared without extra setup. This package keeps no local copy, so an evict is seen by every instance at once.
- Built for a cluster: every command names keys in a single slot, with no multi-key commands, scripts or transactions across keys. Our tests run it on a three-node cluster.

## Valkey commands used

If you limit what the Valkey user may run (ACL), allow these:

| Command | Used for |
|---|---|
| `HMGET` | Reading an entry |
| `HSET`, `DEL`, `PEXPIRE`, `MULTI`, `EXEC` | Writing an entry (replaced in one step) |
| `DEL` | `RemoveAsync` |
| `PEXPIRE` | Moving a sliding expiry (fallback, see above) |
| `ZADD ... GT`, `ZREMRANGEBYSCORE`, `ZREM`, `ZSCAN`, `PEXPIRE ... NX / GT`, `HGET`, `DEL` | Tag eviction (`ZADD`, `ZREMRANGEBYSCORE` and `PEXPIRE` run in `MULTI`/`EXEC`). `RemoveAsync` runs `HGET` and `DEL` together in `MULTI`/`EXEC` (one round trip), then `ZREM` only for a tagged entry |
| `EVAL` / `EVALSHA` | Moving a sliding expiry safely. Recommended; the package works without it |
| `HMGET`, `EXISTS`, `PEXPIRE` | Run inside that script. The server checks them against the user's permissions too, so allow all three together with `EVAL` |

## Connection

The connection string is read by Valkey.Glide, which supports only some StackExchange.Redis keywords. A StackExchange.Redis string will often fail: for example `abortConnect` is rejected. An unsupported keyword makes `AddValkeyCacheManager` throw an `ArgumentException` that names it.

Keywords our tests check on Glide 1.3.0 (other keywords may work too, but we have not checked them): `ssl`, `user`, `password`, `defaultDatabase`, `connectTimeout`, `responseTimeout`, `readFrom`, `protocol`, `name`. For anything else, pass Glide's own options:

```csharp
var configuration = ConfigurationOptions.Parse("localhost:6379");
builder.Services.AddValkeyCacheManager(configuration);
```

TLS: `ssl=true` trusts the certificates your system trusts. For a private CA, call `configuration.TrustIssuer("ca.crt")` on Glide's options before passing them in. This package has no setting that skips certificate checks.

One shared client is created on first use and closed when the app stops.

## Corrupt data

If a stored value cannot be read, it counts as a miss (`GetOrSetAsync` will store a fresh value), but it is not hidden:

- a warning is written to `ILogger<ValkeyCacheManager<T>>` (if logging is set up). It names the key and where the error is, never the data.
- `options.OnDeserializationError = (key, exception) => ...` is called. For unreadable JSON the exception message can quote part of the data, so don't log it as is.

The same applies when the stored expiry information of an entry is damaged (an expiry field that is not a number). The read is a miss, and the next `SetAsync` repairs the key. For this case the warning goes to `ILogger<ValkeyEntryStore>` (an internal type, so filter on the category name `RF.CacheManager.Valkey.Internal.ValkeyEntryStore`).
`OnDeserializationError` is called with a `FormatException` (not a `JsonException`) whose message holds no stored data. This can happen on `RefreshAsync` too, not only on reads.

## Custom implementation and decorators

`ValkeyCacheManager<T>` is public and sealed, so you can wrap it:

```csharp
public sealed class LoggingCache<T>(ValkeyCacheManager<T> inner, ILogger<LoggingCache<T>> log)
    : IValkeyCacheManager<T> where T : class
{
    // forward every member to inner, adding what you need
}

builder.Services.AddValkeyCacheManager("localhost:6379",
    o => o.CustomImplementation = typeof(LoggingCache<>));
```

`CustomImplementation` must be an open generic class with one type parameter that implements `IValkeyCacheManager<T>` for that same `T`. Anything else makes `AddValkeyCacheManager` throw an `ArgumentException`. For a manager for one type only, register it yourself after the call:

```csharp
builder.Services.AddScoped<IValkeyCacheManager<User>, UserCache>();
```

`IValkeyCacheManager<T>` is registered as **Transient** (CacheManager.Redis registers it as Scoped), so you can inject it into singletons and background services. Call `AddValkeyCacheManager` once: a second call throws `InvalidOperationException`.

## Subclasses

A value is stored as its declared type. To cache a subclass, add `[JsonDerivedType(typeof(Sub), "sub")]` to the base class. `GetOrSetAsync` throws if the subclass would lose data. Set `ThrowOnSubclassDataLoss = true` to get the same check on `SetAsync`.
