using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RF.CacheManager.Valkey.Internal;
using RF.CacheManager.Valkey.Tests.Fakers;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

/// <summary>F-16: sliding expiry when the server refuses scripts. These run without a server.</summary>
public class ScriptFallbackTests
{
    private static readonly Exception Refused = new(
        "An error was signalled by the server: - PermissionDenied: User x has no permissions to run the 'evalsha' command");

    private static readonly ValkeyKey Key = new("k");

    private static ValkeyEntryStore NewStore(CapturingLogger<ValkeyEntryStore>? logger) =>
        new(new ValkeyConnection(ConfigurationOptions.Parse("localhost:6379")), null, logger);

    private static Task<bool> Slide(ValkeyEntryStore store, IDatabase db) =>
        store.SlideAsync(db, Key, EntryExpiry.None, TimeSpan.FromMinutes(1).Ticks, "0", "600000000",
            DateTimeOffset.UtcNow, default);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Slide_WhenScriptIsRefused_UsesThePlainExpire_AndReturnsItsResult(bool expireResult)
    {
        var fake = FakeDatabase.Create(out var db);
        fake.ScriptError = Refused;
        fake.ExpireResult = expireResult;

        var result = await Slide(NewStore(new CapturingLogger<ValkeyEntryStore>()), db);

        Assert.Equal(expireResult, result);
        Assert.Equal(1, fake.ExpireCalls);
    }

    [Fact]
    public async Task Slide_AfterTheFirstRefusal_DoesNotSendTheScriptAgain()
    {
        var fake = FakeDatabase.Create(out var db);
        fake.ScriptError = Refused;
        var store = NewStore(new CapturingLogger<ValkeyEntryStore>());

        for (var i = 0; i < 3; i++)
            Assert.True(await Slide(store, db));

        Assert.Equal(1, fake.ScriptCalls);
        Assert.Equal(3, fake.ExpireCalls);
    }

    [Fact]
    public async Task Slide_WhenScriptsAreRefused_WarnsOnce_EvenForParallelReads()
    {
        var fake = FakeDatabase.Create(out var db);
        fake.ScriptError = Refused;
        var gate = new TaskCompletionSource();
        fake.ScriptGate = gate.Task;
        var logger = new CapturingLogger<ValkeyEntryStore>();
        var store = NewStore(logger);

        // All 20 reads are inside the script call before any of them fails.
        var reads = Enumerable.Range(0, 20).Select(_ => Slide(store, db)).ToList();
        Assert.Equal(20, fake.ScriptCalls);
        gate.SetResult();
        await Task.WhenAll(reads);
        await Slide(store, db);

        var warnings = logger.Entries.Where(e => e.Level == LogLevel.Warning).ToList();
        Assert.Single(warnings);
        Assert.Contains("EVAL", warnings[0].Message);
    }

    [Fact]
    public async Task Slide_WhenACommandInsideTheScriptIsRefused_UsesThePlainExpire()
    {
        var fake = FakeDatabase.Create(out var db);
        fake.ScriptError = new Exception(
            "ACL failure in script: User x has no permissions to run the 'exists' command");

        Assert.True(await Slide(NewStore(new CapturingLogger<ValkeyEntryStore>()), db));
        Assert.Equal(1, fake.ExpireCalls);
    }

    [Fact]
    public async Task Slide_WhenScriptsAreRefused_WorksWithoutALogger()
    {
        var fake = FakeDatabase.Create(out var db);
        fake.ScriptError = Refused;

        Assert.True(await Slide(NewStore(null), db));
    }

    [Theory]
    [InlineData("connection reset by peer")]
    [InlineData("ERR value is not an integer or out of range")]
    public async Task Slide_WhenTheScriptFailsForAnotherReason_Throws_AndDoesNotFallBack(string message)
    {
        var fake = FakeDatabase.Create(out var db);
        fake.ScriptError = new Exception(message);
        var logger = new CapturingLogger<ValkeyEntryStore>();
        var store = NewStore(logger);

        var thrown = await Assert.ThrowsAsync<Exception>(() => Slide(store, db));

        Assert.Equal(message, thrown.Message);
        Assert.Equal(0, fake.ExpireCalls);
        Assert.Empty(logger.Entries);

        // Nothing was remembered: the next read tries the script again.
        await Assert.ThrowsAsync<Exception>(() => Slide(store, db));
        Assert.Equal(2, fake.ScriptCalls);
    }

    [Fact]
    public async Task Slide_WhenTheScriptTimesOut_Throws_AndDoesNotFallBack()
    {
        var fake = FakeDatabase.Create(out var db);
        fake.ScriptError = new TimeoutException("NOPERM-looking text must not matter for a timeout");

        await Assert.ThrowsAsync<TimeoutException>(() => Slide(NewStore(null), db));

        Assert.Equal(0, fake.ExpireCalls);
    }
}
