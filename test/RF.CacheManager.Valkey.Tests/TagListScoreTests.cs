using System;
using RF.CacheManager.Valkey.Internal;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

/// <summary>F-24: the score of a tag-list name that has no absolute expiry. Runs without a server.</summary>
public class TagListScoreTests
{
    [Fact]
    public void NoExpiryScore_IsFinite_BecauseGlide1_2_0CannotReadInfFromAScan()
        => Assert.True(double.IsFinite(ValkeyEntryStore.NoExpiryScore));

    [Fact]
    public void NoExpiryScore_IsLaterThanAnyAbsoluteExpiry_SoSuchNamesAreNeverPruned()
        => Assert.True(ValkeyEntryStore.NoExpiryScore > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds());
}
