using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using RF.CacheManager.Valkey.Interfaces;
using RF.CacheManager.Valkey.Internal;

namespace RF.CacheManager.Valkey.Services;

/// <summary>
/// The default <see cref="IValkeyCacheManager{TEntity}"/>. It is public and sealed so it can be wrapped
/// by a decorator that is registered through <see cref="ValkeyCacheManagerOptions.CustomImplementation"/>.
/// </summary>
public sealed class ValkeyCacheManager<TEntity>(
    IValkeyEntryStore store,
    ValkeyCacheManagerOptions settings,
    ILogger<ValkeyCacheManager<TEntity>>? logger = null) : IValkeyCacheManager<TEntity>, IValkeyTagCache<TEntity>
    where TEntity : class
{
    private static readonly JsonSerializerOptions DefaultSerializerOptions = new(JsonSerializerDefaults.General);

    // Subclasses that passed the round-trip check, per options instance. It is static so a scoped manager reuses it,
    // and it only holds passes, never failures. The options are meant to be set before the first cache call, so a pass
    // stays true.
    private static readonly ConditionalWeakTable<JsonSerializerOptions, ConcurrentDictionary<Type, bool>> PassedChecks = new();

    public async Task<TEntity?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (!key.HasValue()) return null;

        var cached = await store.GetAsync(key, cancellationToken).ConfigureAwait(false);
        return cached is null ? null : Deserialize(key, cached);
    }

    public async Task<TResult> GetOrSetAsync<TResult>(string key, Func<CancellationToken, Task<TResult>> factory,
        DistributedCacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        where TResult : TEntity?
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);
        TagKeys.ThrowIfReserved(key);
        ArgumentNullException.ThrowIfNull(factory);
        EnsureCanRoundTrip<TResult>();

        var cached = await store.GetAsync(key, cancellationToken).ConfigureAwait(false);
        if (cached is not null)
        {
            var cachedEntity = Deserialize(key, cached);
            if (cachedEntity is TResult cachedResult) return cachedResult;
            if (cachedEntity is not null)
                throw new InvalidOperationException(
                    $"The cached value for key '{key}' is {cachedEntity.GetType().Name}, not {typeof(TResult).Name}. " +
                    "Use a different key for each type.");
        }

        // Check the expiry now, so invalid options fail before the factory's work is done and lost.
        var effectiveOptions = options ?? settings.DefaultCacheOptions;
        EntryExpiry.ForWrite(effectiveOptions, DateTimeOffset.UtcNow);

        var entity = await factory(cancellationToken).ConfigureAwait(false);
        if (entity is null) return entity;

        await store.SetAsync(key, Serialize(entity), effectiveOptions, cancellationToken)
            .ConfigureAwait(false);

        return entity;
    }

    public Task SetAsync(string key, TEntity entity, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(entity);

        return store.SetAsync(key, Serialize(entity), settings.DefaultCacheOptions, cancellationToken);
    }

    public Task SetAsync(string key, TEntity entity, DistributedCacheEntryOptions options,
        CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(options);

        return store.SetAsync(key, Serialize(entity), options, cancellationToken);
    }

    public Task SetAsync(string key, TEntity entity, DistributedCacheEntryOptions? options,
        IReadOnlyCollection<string> tags, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(entity);
        TagKeys.Validate(tags);

        return store.SetAsync(key, Serialize(entity), options ?? settings.DefaultCacheOptions, tags, cancellationToken);
    }

    public Task<long> EvictByTagAsync(string tag, CancellationToken cancellationToken = default)
        => store.EvictByTagAsync(tag, cancellationToken);

    public async Task RefreshAsync(string key, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);

        await store.RefreshAsync(key, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> TryRefreshAsync(string key, CancellationToken cancellationToken = default)
        => key.HasValue() && !TagKeys.IsReserved(key) ? store.RefreshAsync(key, cancellationToken) : Task.FromResult(false);

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        KeyGuard.ThrowIfNullOrWhiteSpace(key);

        return store.RemoveAsync(key, cancellationToken);
    }

    public async Task<bool> TryRemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        if (!key.HasValue() || TagKeys.IsReserved(key)) return false;

        await store.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
        return true;
    }

    // A subclass result is only safe to cache if the serializer writes and reads it back as that subclass.
    // Otherwise the next read returns a TEntity, so fail on the first call instead of the second.
    private void EnsureCanRoundTrip<TResult>()
    {
        if (typeof(TResult) == typeof(TEntity)) return;

        var serializerOptions = SerializerOptions;
        if (PassedChecks.TryGetValue(serializerOptions, out var passed) && passed.ContainsKey(typeof(TResult))) return;

        if (!HasTypeName(GetEntityTypeInfo(), typeof(TResult)))
            throw SubclassDataLoss(typeof(TResult));

        PassedChecks.GetValue(serializerOptions, static _ => new ConcurrentDictionary<Type, bool>())[typeof(TResult)] = true;
    }

    // Opt-in check on the value being written: its runtime type can be a subclass even when its declared type isn't.
    private void EnsureNoDataLoss(TEntity entity)
    {
        if (!settings.ThrowOnSubclassDataLoss || entity is null) return;

        var runtimeType = entity.GetType();
        var type = runtimeType;
        // Generated proxies (such as EF Core lazy loading) add no data of their own.
        if (type.Assembly.IsDynamic && type.BaseType is not null) type = type.BaseType;
        if (type == typeof(TEntity)) return;

        // Collections, dictionaries, object and custom converters are not written member by member.
        var typeInfo = GetEntityTypeInfo();
        if (typeInfo.Kind != JsonTypeInfoKind.Object) return;
        if (!HasTypeName(typeInfo, type)) throw SubclassDataLoss(type);

        // The serializer sees the proxy's own type, which isn't listed, and this setting writes it as TEntity.
        if (type != runtimeType && typeInfo.PolymorphismOptions!.UnknownDerivedTypeHandling ==
            JsonUnknownDerivedTypeHandling.FallBackToBaseType)
            throw new InvalidOperationException(
                $"IValkeyCacheManager<{typeof(TEntity).Name}> can't cache a generated proxy of {type.Name}: " +
                $"FallBackToBaseType would keep only the {typeof(TEntity).Name} fields. " +
                $"Use FallBackToNearestAncestor on {typeof(TEntity).Name}, or store a plain {type.Name}.");
    }

    private JsonSerializerOptions SerializerOptions => settings.SerializerOptions ?? DefaultSerializerOptions;

    private JsonTypeInfo GetEntityTypeInfo()
    {
        // The type-info lookup needs read-only options. Once the serializer has locked the app's options they are used
        // directly (the lookup is cached on them). While they are still open, look up on a throwaway copy so the library
        // doesn't lock them, and so a converter added later is seen by the next check. A default resolver set directly on
        // the options is copied too, because it locks its Modifiers once it resolves a type. One wrapped by
        // JsonTypeInfoResolver.Combine, or a subclass of it, is shared and does get locked.
        var serializerOptions = SerializerOptions;
        if (serializerOptions.IsReadOnly) return serializerOptions.GetTypeInfo(typeof(TEntity));

        var copy = new JsonSerializerOptions(serializerOptions);
        // A default resolver locks its Modifiers once it resolves a type, so check with a copy of it too.
        if (serializerOptions.TypeInfoResolver?.GetType() == typeof(DefaultJsonTypeInfoResolver))
        {
            var resolver = new DefaultJsonTypeInfoResolver();
            foreach (var modifier in ((DefaultJsonTypeInfoResolver)serializerOptions.TypeInfoResolver).Modifiers)
                resolver.Modifiers.Add(modifier);
            copy.TypeInfoResolver = resolver;
        }
        copy.MakeReadOnly(populateMissingResolver: true);
        return copy.GetTypeInfo(typeof(TEntity));
    }

    // Only a [JsonDerivedType] with a name stores the type, which is needed to read the value back as that type.
    private static bool HasTypeName(JsonTypeInfo typeInfo, Type type)
        => typeInfo.PolymorphismOptions?.DerivedTypes
            .Any(d => d.DerivedType == type && d.TypeDiscriminator is not null) == true;

    private static InvalidOperationException SubclassDataLoss(Type type)
        => new(
            $"IValkeyCacheManager<{typeof(TEntity).Name}> can't cache {type.Name}: only the {typeof(TEntity).Name} fields would be kept. " +
            $"Use IValkeyCacheManager<{type.Name}>, or add or replace this line on {typeof(TEntity).Name}: [JsonDerivedType(typeof({type.Name}), \"{type.Name.ToLowerInvariant()}\")].");

    // Data that cannot be read is still a miss (so GetOrSetAsync rewrites it), but it is reported.
    // The log names the key and where the error is, never the cached data. The callback gets the full exception.
    private TEntity? Deserialize(string key, byte[] bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<TEntity>(bytes, SerializerOptions);
        }
        catch (JsonException exception)
        {
            ReportCorruptData(key, exception);
            return null;
        }
    }

    private void ReportCorruptData(string key, JsonException exception)
    {
        // The exception itself is not logged: a JSON error message can quote part of the data.
        logger?.LogWarning(
            "Cached value for key '{Key}' could not be read as {EntityType} ({ErrorType} at path {Path}, line {Line}, position {Position}) and was treated as a miss.",
            key, typeof(TEntity).Name, exception.GetType().Name, exception.Path, exception.LineNumber, exception.BytePositionInLine);

        if (settings.OnDeserializationError is not { } callback) return;

        try
        {
            callback(key, exception);
        }
        catch (Exception callbackException)
        {
            logger?.LogError(callbackException,
                "OnDeserializationError threw for key '{Key}'. The read still returned a miss.", key);
        }
    }

    private byte[] Serialize(TEntity entity)
    {
        EnsureNoDataLoss(entity);

        return JsonSerializer.SerializeToUtf8Bytes(entity, SerializerOptions);
    }
}
