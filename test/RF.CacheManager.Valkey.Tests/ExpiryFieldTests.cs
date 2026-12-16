using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using RF.CacheManager.Valkey.Internal;
using RF.CacheManager.Valkey.Tests.Fakers;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

/// <summary>F-14: an unreadable expiry field is a corrupt entry, not "never expires". These run without a server.</summary>
public class ExpiryFieldTests
{
    private static ValkeyEntryStore NewStore(CapturingLogger<ValkeyEntryStore>? logger,
        Action<string, Exception>? callback = null) =>
        new(new ValkeyConnection(ConfigurationOptions.Parse("localhost:6379")), null, logger, callback);

    [Theory]
    [InlineData("abc", "-1", "absexp")]
    [InlineData("-1", "abc", "sldexp")]
    [InlineData("12.5", "-1", "absexp")]
    [InlineData("", "-1", "absexp")]
    public void UnreadableField_IsNotReadable_LogsOnce_AndNamesKeyAndFieldButNotTheValue(
        string rawAbsolute, string rawSliding, string field)
    {
        var logger = new CapturingLogger<ValkeyEntryStore>();

        var readable = NewStore(logger).TryReadExpiry("my-key", rawAbsolute, rawSliding, out _, out _);

        Assert.False(readable);
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("my-key", warning.Message);
        Assert.Contains(field, warning.Message);
    }

    [Fact]
    public void BothFieldsUnreadable_LogsOnce()
    {
        var logger = new CapturingLogger<ValkeyEntryStore>();

        Assert.False(NewStore(logger).TryReadExpiry("k", "abc", "def", out _, out _));

        Assert.Single(logger.Entries);
    }

    [Fact]
    public void UnreadableField_CallsTheCallback_WithTheKey_AndAnErrorThatHoldsNoValue()
    {
        var calls = new List<(string Key, Exception Error)>();

        NewStore(new CapturingLogger<ValkeyEntryStore>(), (key, error) => calls.Add((key, error)))
            .TryReadExpiry("my-key", "secret-text", "-1", out _, out _);

        var call = Assert.Single(calls);
        Assert.Equal("my-key", call.Key);
        Assert.Contains("absexp", call.Error.Message);
        Assert.DoesNotContain("secret-text", call.Error.Message);
    }

    [Fact]
    public void WhenTheCallbackThrows_ItIsLogged_AndTheEntryIsStillNotReadable()
    {
        var logger = new CapturingLogger<ValkeyEntryStore>();
        var store = NewStore(logger, (_, _) => throw new InvalidOperationException("boom"));

        Assert.False(store.TryReadExpiry("k", "abc", "-1", out _, out _));

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception is InvalidOperationException);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("-1", null)]
    [InlineData(null, "600000000")]
    public void MissingField_MeansNone_AndIsNotReported(string? rawAbsolute, string? rawSliding)
    {
        var logger = new CapturingLogger<ValkeyEntryStore>();
        var calls = 0;
        var store = NewStore(logger, (_, _) => calls++);

        var readable = store.TryReadExpiry("k",
            rawAbsolute is null ? ValkeyValue.Null : rawAbsolute,
            rawSliding is null ? ValkeyValue.Null : rawSliding, out var absolute, out var sliding);

        Assert.True(readable);
        Assert.Equal(rawAbsolute is null ? EntryExpiry.None : -1, absolute);
        Assert.Equal(rawSliding is null ? EntryExpiry.None : 600000000, sliding);
        Assert.Empty(logger.Entries);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void NumbersAreRead_IncludingNone()
    {
        var logger = new CapturingLogger<ValkeyEntryStore>();

        Assert.True(NewStore(logger).TryReadExpiry("k", "639000000000000000", "-1", out var absolute, out var sliding));

        Assert.Equal(639000000000000000, absolute);
        Assert.Equal(EntryExpiry.None, sliding);
        Assert.Empty(logger.Entries);
    }
}
