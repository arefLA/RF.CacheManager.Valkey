using System;
using Microsoft.Extensions.Caching.Distributed;

namespace RF.CacheManager.Valkey.Internal;

/// <summary>Expiry rules for an entry. Stored as UTC ticks (<see cref="None"/> = not set), as in Microsoft's Redis cache.</summary>
internal static class EntryExpiry
{
    public const long None = -1;

    /// <summary>The values to store for an entry written at <paramref name="now"/>.</summary>
    /// <returns>Absolute expiry ticks, sliding window ticks, and the time Valkey should keep the key (null = forever).</returns>
    public static (long AbsoluteTicks, long SlidingTicks, TimeSpan? Ttl) ForWrite(
        DistributedCacheEntryOptions? options, DateTimeOffset now)
    {
        if (options is null) return (None, None, null);

        DateTimeOffset? absolute = null;
        if (options.AbsoluteExpirationRelativeToNow is { } relative)
        {
            if (relative <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(options),
                    relative, "AbsoluteExpirationRelativeToNow must be positive. For example: AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5).");
            absolute = now + relative;
        }
        else if (options.AbsoluteExpiration is { } fixedTime)
        {
            if (fixedTime <= now)
                throw new ArgumentOutOfRangeException(nameof(options),
                    fixedTime, "AbsoluteExpiration must be in the future. For example: AbsoluteExpiration = DateTimeOffset.UtcNow.AddMinutes(5).");
            absolute = fixedTime;
        }

        if (options.SlidingExpiration is { } sliding && sliding <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options),
                sliding, "SlidingExpiration must be positive. For example: SlidingExpiration = TimeSpan.FromMinutes(20).");

        var absoluteTicks = absolute?.UtcTicks ?? None;
        var slidingTicks = options.SlidingExpiration?.Ticks ?? None;

        return (absoluteTicks, slidingTicks, TimeLeft(absoluteTicks, slidingTicks, now));
    }

    /// <summary>True when the absolute expiry has passed.</summary>
    public static bool IsExpired(long absoluteTicks, DateTimeOffset now)
        => absoluteTicks != None && absoluteTicks <= now.UtcTicks;

    /// <summary>
    /// How long Valkey should keep the key: the sliding window, capped by the time left to the absolute expiry.
    /// Null means no expiry. Always at least one millisecond.
    /// </summary>
    public static TimeSpan? TimeLeft(long absoluteTicks, long slidingTicks, DateTimeOffset now)
    {
        TimeSpan? ttl = null;
        if (slidingTicks != None) ttl = TimeSpan.FromTicks(slidingTicks);
        if (absoluteTicks != None)
        {
            var untilAbsolute = TimeSpan.FromTicks(absoluteTicks - now.UtcTicks);
            if (ttl is null || untilAbsolute < ttl) ttl = untilAbsolute;
        }

        return ttl is { } value && value < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : ttl;
    }
}
