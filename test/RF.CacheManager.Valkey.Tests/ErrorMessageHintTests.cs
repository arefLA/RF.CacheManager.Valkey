using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using RF.CacheManager.Valkey.Extensions;
using RF.CacheManager.Valkey.Services;
using RF.CacheManager.Valkey.Tests.Fakers;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

/// <summary>
/// The error messages a user sees through the public methods say how to fix the problem.
/// These run without a server. They check one key phrase, not the whole text.
/// </summary>
public class ErrorMessageHintTests
{
    private readonly FakeEntryStore _store = new();

    private ValkeyCacheManager<Person> Cache() => new(_store, new ValkeyCacheManagerOptions());

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task BlankKey_EveryMethod_SaysWhatToPass(string key)
    {
        var cache = Cache();
        var person = new Person();

        foreach (var call in new Func<Task>[]
                 {
                     () => cache.GetAsync(key),
                     () => cache.SetAsync(key, person),
                     () => cache.SetAsync(key, person, ["tag"]),
                     () => cache.GetOrSetAsync(key, _ => Task.FromResult(person)),
                     () => cache.RefreshAsync(key),
                     () => cache.RemoveAsync(key)
                 })
        {
            var exception = await Assert.ThrowsAsync<ArgumentException>(call);

            Assert.Contains("must not be blank", exception.Message);
            Assert.Contains("user:42", exception.Message);
        }
    }

    [Fact]
    public async Task ReservedKey_EveryMethod_SaysToUseAnotherKey()
    {
        var cache = Cache();
        var person = new Person();
        const string key = "__rf_tag__:x";

        foreach (var call in new Func<Task>[]
                 {
                     () => cache.GetAsync(key),
                     () => cache.SetAsync(key, person),
                     () => cache.SetAsync(key, person, ["tag"]),
                     () => cache.GetOrSetAsync(key, _ => Task.FromResult(person)),
                     () => cache.RefreshAsync(key),
                     () => cache.RemoveAsync(key)
                 })
        {
            var exception = await Assert.ThrowsAsync<ArgumentException>(call);

            Assert.Contains("Use a key that does not start with it", exception.Message);
        }
    }

    [Theory]
    [InlineData("", "Pass a non-blank text")]
    [InlineData(" a ", "Trim it")]
    public async Task SetAsync_BadTag_SaysHowToFixIt(string tag, string hint)
    {
        var exception = await Assert.ThrowsAsync<ArgumentException>(
            () => Cache().SetAsync("k", new Person(), [tag]));

        Assert.Contains(hint, exception.Message);
    }

    [Fact]
    public async Task SetAsync_TagTooLong_SaysToShortenIt()
    {
        var exception = await Assert.ThrowsAsync<ArgumentException>(
            () => Cache().SetAsync("k", new Person(), [new string('a', 257)]));

        Assert.Contains("shorter tag", exception.Message);
    }

    [Fact]
    public async Task SetAsync_TooManyTags_SaysToPassFewer()
    {
        var tags = new string[33];
        for (var i = 0; i < tags.Length; i++) tags[i] = "t" + i;

        var exception = await Assert.ThrowsAsync<ArgumentException>(
            () => Cache().SetAsync("k", new Person(), tags));

        Assert.Contains("Pass fewer tags", exception.Message);
    }

    [Fact]
    public async Task GetOrSetAsync_PastAbsoluteExpiry_GivesAValidExample_AndDoesNotRunTheFactory()
    {
        var ran = false;
        var options = new DistributedCacheEntryOptions { AbsoluteExpiration = DateTimeOffset.UtcNow.AddMinutes(-1) };

        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Cache().GetOrSetAsync("k", _ => { ran = true; return Task.FromResult(new Person()); }, options));

        Assert.Contains("DateTimeOffset.UtcNow.AddMinutes(5)", exception.Message);
        Assert.False(ran);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void AddValkeyCacheManager_BlankConnectionString_SaysWhatToPass(string connectionString)
    {
        var exception = Assert.Throws<ArgumentException>(
            () => new ServiceCollection().AddValkeyCacheManager(connectionString));

        Assert.Contains("localhost:6379", exception.Message);
        Assert.DoesNotContain("user:42", exception.Message);
    }
}
