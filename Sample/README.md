# Sample

A small ASP.NET Core app that uses `RF.CacheManager.Valkey`. It shows:

- registration with `AddValkeyCacheManager`
- `SetAsync`, `GetAsync`, `RemoveAsync` (returns `true` when something was removed)
- tags: save several entries with one tag (`SetAsync(key, value, tags: [...])`), remove them all with `IValkeyTagEvictor.EvictByTagAsync`

## Run it

1. Start Valkey: `docker compose -f Sample/docker-compose.yml up -d`
2. Start the app: `dotnet run --project Sample --framework net10.0 --urls http://localhost:5000` (or `--framework net8.0`)
3. Try the calls in `Sample/requests.http` (or use curl).
4. Stop Valkey: `docker compose -f Sample/docker-compose.yml down`

Without Compose: `docker run -d -p 6379:6379 valkey/valkey:8`

To use another server, change `Valkey` in `appsettings.json`.
