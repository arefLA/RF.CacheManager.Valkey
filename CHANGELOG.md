# Changelog

All notable changes to RF.CacheManager.Valkey are documented here.
Versions follow [Semantic Versioning](https://semver.org/).

---

## [0.1.0] — 2026-12-18

First release.

### Added

- A typed Valkey cache: inject `IValkeyCacheManager<T>` to get, set, get-or-set, refresh and remove entries. Async only. Values are stored as JSON with System.Text.Json.
- Sliding and absolute expiry, using `DistributedCacheEntryOptions`.
- One-line registration for ASP.NET Core: `AddValkeyCacheManager`, with `ValkeyCacheManagerOptions` (for example `InstanceName`).
- Tag eviction: store an entry with tags, then remove every entry with a tag using `IValkeyTagEvictor.EvictByTagAsync`. Tag lists clean up their own expired names.
- Built on the official Valkey Glide client (`Valkey.Glide` 1.3.0, exact version). Tested with TLS, a three-node cluster, and data written by Microsoft's Redis cache.
- The package ships its XML documentation, with a short code example on each public method.
- `llms.txt` at the repo root and a "Using this package with AI tools" section in the package README.
- Error messages for a blank key, a reserved key, an invalid tag, an invalid expiry, a failed write, and use after shutdown say how to fix the problem.
- Package metadata for nuget.org: description, tags, MIT license, icon, package README, repository URL, Source Link and a symbols package (`.snupkg`).
- A sample ASP.NET Core app in `Sample/` (not part of the package).
