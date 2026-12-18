# Changelog

All notable changes to RF.CacheManager.Valkey are documented here.
Versions follow [Semantic Versioning](https://semver.org/).

---

## [Unreleased]

### Added

- The package now ships its XML documentation, so editors and AI tools show it.
- A short code example in the XML docs of each public method (`IValkeyCacheManager<T>`, `IValkeyTagEvictor`, `AddValkeyCacheManager`, `ValkeyCacheManagerOptions`).
- `llms.txt` at the repo root and a "Using this package with AI tools" section in the package README.
- Package metadata for nuget.org: description, tags, MIT license, icon, package README, repository URL, Source Link and a symbols package (`.snupkg`).

### Changed

- Error messages for a blank key, a reserved key, an invalid tag, an invalid expiry, a failed write, and use after shutdown now say how to fix the problem.
