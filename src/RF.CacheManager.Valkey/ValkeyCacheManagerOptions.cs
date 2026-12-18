using System;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;

namespace RF.CacheManager.Valkey;

/// <summary>Settings for <c>AddValkeyCacheManager</c>.</summary>
/// <example>
/// <code>
/// builder.Services.AddValkeyCacheManager("localhost:6379", options =&gt;
/// {
///     options.InstanceName = "myapp:";
///     options.DefaultCacheOptions = new DistributedCacheEntryOptions
///     {
///         SlidingExpiration = TimeSpan.FromMinutes(20)
///     };
/// });
/// </code>
/// </example>
public class ValkeyCacheManagerOptions
{
    /// <summary>Text put in front of every key, so several apps can share one Valkey server. Default: none.</summary>
    public string? InstanceName { get; set; }

    /// <summary>How values are written and read as JSON. Default: <c>JsonSerializerDefaults.General</c>.
    /// The serializer makes these options read-only the first time they are used, so set everything before the first cache call.</summary>
    public JsonSerializerOptions? SerializerOptions { get; set; }

    /// <summary>Expiry used when <c>SetAsync</c> or <c>GetOrSetAsync</c> is called without options. Default: no expiry.</summary>
    public DistributedCacheEntryOptions? DefaultCacheOptions { get; set; }

    /// <summary>
    /// Replaces the default <c>ValkeyCacheManager&lt;&gt;</c>. Must be an open generic class with one type parameter
    /// that implements <c>IValkeyCacheManager&lt;T&gt;</c> for that same <c>T</c>, for example a decorator
    /// that takes <c>ValkeyCacheManager&lt;T&gt;</c> in its constructor. It sees every <c>SetAsync</c>, tagged ones too. An invalid type makes
    /// <c>AddValkeyCacheManager</c> throw. For a manager for one type only, register it yourself after the call.
    /// </summary>
    public Type? CustomImplementation { get; set; }

    /// <summary>
    /// When true, storing a subclass that would lose data (the serializer would write only the declared type's fields)
    /// throws instead. Default: false.
    /// </summary>
    public bool ThrowOnSubclassDataLoss { get; set; }

    /// <summary>
    /// Called with the key and the error when stored data cannot be read. The read still returns a miss.
    /// For unreadable JSON, the exception message can quote part of the data. For an unreadable expiry field the
    /// exception is a <see cref="FormatException"/> with no stored data in it, and the callback can also run during
    /// <c>RefreshAsync</c>. An exception thrown by this callback is caught and logged.
    /// </summary>
    public Action<string, Exception>? OnDeserializationError { get; set; }
}
