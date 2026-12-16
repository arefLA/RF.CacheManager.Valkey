# RF.CacheManager.Valkey

A typed Valkey caching helper for .NET, built on the official `Valkey.Glide` client. It is the Valkey sibling of [CacheManager.Redis](https://github.com/arefLA/CacheManager.Redis).

> Work in progress. Nothing is released yet.

## Quick start

```csharp
builder.Services.AddValkeyCacheManager("localhost:6379", o => o.InstanceName = "myapp:");

public class UserService(IValkeyCacheManager<User> cache)
{
    public Task<User> GetAsync(int id, CancellationToken ct) =>
        cache.GetOrSetAsync($"user:{id}", token => LoadUserAsync(id, token), cancellationToken: ct);
}
```

Async only (Glide has no sync API), `net8.0` and `net10.0`. Entries can also carry tags, and one call removes every entry with a tag (`IValkeyTagCache<T>`). See [the package README](src/RF.CacheManager.Valkey/README.md) for expiry, tag eviction, connection strings, corrupt-data reporting and custom implementations.

## Running the tests

Unit tests need nothing. Tests that need a real server run only when `VALKEY_URL` is set:

```
docker run -d -p 6379:6379 valkey/valkey:8
VALKEY_URL=localhost:6379 dotnet test
```

