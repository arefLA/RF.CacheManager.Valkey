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

Async only (Glide has no sync API), `net8.0` and `net10.0`. Entries can also carry tags, and one call removes every entry with a tag (`IValkeyTagEvictor`). See [the package README](src/RF.CacheManager.Valkey/README.md) for expiry, tag eviction, connection strings, corrupt-data reporting and custom implementations.

AI tools: [`llms.txt`](llms.txt) is a short guide to the package. The XML docs ship with the package and include a code example for each method you call.

## Sample

[`Sample/`](Sample/README.md) is a small ASP.NET Core app that shows registration, Get/Set/Remove and tag eviction. It includes a `docker-compose.yml` that starts Valkey.

## Running the tests

Unit tests need nothing. Tests that need a real server are skipped unless their variable is set. To start all the servers (needs Docker and `openssl`) and see the variables:

```
test/docker/up.sh      # prints the export lines, then:
dotnet test
test/docker/down.sh
```

| Variable | Server | Tests |
|---|---|---|
| `VALKEY_URL` | Valkey on `localhost:6379` | Store, tags, connection |
| `VALKEY_TLS_URL`, `VALKEY_TLS_CA` | Valkey with TLS on `localhost:6390` and the CA file `up.sh` makes | TLS |
| `VALKEY_CLUSTER_URL` | Three-node cluster, one address, `127.0.0.1:7100` | Cluster, tag eviction across slots |
| `REDIS_URL` | Redis on `localhost:6391` | Reading data written by Microsoft's Redis cache |

For just one server: `docker run -d -p 6379:6379 valkey/valkey:8` and `VALKEY_URL=localhost:6379 dotnet test`.
