using System;
using Microsoft.Extensions.Caching.Distributed;
using RF.CacheManager.Valkey.Internal;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

public class EntryExpiryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NoOptions_NothingStored_NoTtl()
    {
        var (absolute, sliding, ttl) = EntryExpiry.ForWrite(null, Now);

        Assert.Equal(EntryExpiry.None, absolute);
        Assert.Equal(EntryExpiry.None, sliding);
        Assert.Null(ttl);
    }

    [Fact]
    public void AbsoluteRelativeToNow_TtlIsThatSpan()
    {
        var options = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) };

        var (absolute, sliding, ttl) = EntryExpiry.ForWrite(options, Now);

        Assert.Equal(Now.AddMinutes(5).UtcTicks, absolute);
        Assert.Equal(EntryExpiry.None, sliding);
        Assert.Equal(TimeSpan.FromMinutes(5), ttl);
    }

    [Fact]
    public void AbsoluteExpiration_TtlIsTimeUntilThen()
    {
        var options = new DistributedCacheEntryOptions { AbsoluteExpiration = Now.AddHours(1) };

        var (absolute, _, ttl) = EntryExpiry.ForWrite(options, Now);

        Assert.Equal(Now.AddHours(1).UtcTicks, absolute);
        Assert.Equal(TimeSpan.FromHours(1), ttl);
    }

    [Fact]
    public void Sliding_TtlIsTheWindow()
    {
        var options = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(20) };

        var (absolute, sliding, ttl) = EntryExpiry.ForWrite(options, Now);

        Assert.Equal(EntryExpiry.None, absolute);
        Assert.Equal(TimeSpan.FromMinutes(20).Ticks, sliding);
        Assert.Equal(TimeSpan.FromMinutes(20), ttl);
    }

    [Fact]
    public void SlidingLongerThanAbsolute_TtlIsCappedByAbsolute()
    {
        var options = new DistributedCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromHours(1),
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10)
        };

        var (_, _, ttl) = EntryExpiry.ForWrite(options, Now);

        Assert.Equal(TimeSpan.FromMinutes(10), ttl);
    }

    [Fact]
    public void SlidingShorterThanAbsolute_TtlIsTheWindow()
    {
        var options = new DistributedCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromMinutes(1),
            AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1)
        };

        var (_, _, ttl) = EntryExpiry.ForWrite(options, Now);

        Assert.Equal(TimeSpan.FromMinutes(1), ttl);
    }

    [Fact]
    public void SlideLater_IsCappedByTimeLeftToAbsolute()
    {
        var absolute = Now.AddMinutes(10).UtcTicks;
        var sliding = TimeSpan.FromMinutes(8).Ticks;

        var ttl = EntryExpiry.TimeLeft(absolute, sliding, Now.AddMinutes(5));

        Assert.Equal(TimeSpan.FromMinutes(5), ttl);
    }

    [Fact]
    public void IsExpired_TrueOnlyWhenAbsoluteHasPassed()
    {
        Assert.False(EntryExpiry.IsExpired(EntryExpiry.None, Now));
        Assert.False(EntryExpiry.IsExpired(Now.AddSeconds(1).UtcTicks, Now));
        Assert.True(EntryExpiry.IsExpired(Now.UtcTicks, Now));
        Assert.True(EntryExpiry.IsExpired(Now.AddSeconds(-1).UtcTicks, Now));
    }

    [Fact]
    public void TinyTtl_IsRaisedToOneMillisecond()
    {
        var ttl = EntryExpiry.TimeLeft(Now.AddTicks(10).UtcTicks, EntryExpiry.None, Now);

        Assert.Equal(TimeSpan.FromMilliseconds(1), ttl);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(1500)]
    public void FractionalSecondTtl_IsKeptExactly_NotRoundedToWholeSeconds(int milliseconds)
    {
        var options = new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMilliseconds(milliseconds)
        };

        var (_, _, ttl) = EntryExpiry.ForWrite(options, Now);

        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), ttl);
    }

    [Fact]
    public void SlideLater_FractionalTimeLeftToAbsolute_IsKeptExactly()
    {
        var absolute = Now.AddMilliseconds(1500).UtcTicks;

        var ttl = EntryExpiry.TimeLeft(absolute, TimeSpan.FromMinutes(5).Ticks, Now);

        Assert.Equal(TimeSpan.FromMilliseconds(1500), ttl);
    }

    [Fact]
    public void AbsoluteInThePast_Throws()
    {
        var options = new DistributedCacheEntryOptions { AbsoluteExpiration = Now.AddSeconds(-1) };

        Assert.Throws<ArgumentOutOfRangeException>(() => EntryExpiry.ForWrite(options, Now));
    }

    [Fact]
    public void NonPositiveRelativeOrSliding_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => EntryExpiry.ForWrite(
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.Zero }, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => EntryExpiry.ForWrite(
            new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromSeconds(-1) }, Now));
    }
}
