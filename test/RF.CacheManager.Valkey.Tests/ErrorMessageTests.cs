using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using RF.CacheManager.Valkey.Internal;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

/// <summary>Error messages say how to fix the problem, not only what is wrong.</summary>
public class ErrorMessageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BlankKey_SaysWhatToPass()
    {
        var exception = Assert.Throws<ArgumentException>(() => KeyGuard.ThrowIfNullOrWhiteSpace(" ", "key"));

        Assert.Contains("must not be blank", exception.Message);
        Assert.Contains("user:42", exception.Message);
    }

    [Fact]
    public void BlankConnectionString_SaysWhatToPass()
    {
        var exception = Assert.Throws<ArgumentException>(() => KeyGuard.ThrowIfNullOrWhiteSpace("", "connectionString"));

        Assert.Contains("localhost:6379", exception.Message);
        Assert.DoesNotContain("user:42", exception.Message);
    }

    [Fact]
    public void ReservedKey_SaysToUseAnotherKey()
    {
        var exception = Assert.Throws<ArgumentException>(() => TagKeys.ThrowIfReserved(TagKeys.ReservedPrefix + "x"));

        Assert.Contains("Use a key that does not start with it", exception.Message);
    }

    [Theory]
    [InlineData("", "Pass a non-blank text")]
    [InlineData(" a", "Trim it")]
    public void BadTag_SaysHowToFixIt(string tag, string hint)
    {
        var exception = Assert.Throws<ArgumentException>(() => TagKeys.ValidateTag(tag));

        Assert.Contains(hint, exception.Message);
    }

    [Fact]
    public void TooLongTag_SaysToShortenIt()
    {
        var exception = Assert.Throws<ArgumentException>(() => TagKeys.ValidateTag(new string('a', 257)));

        Assert.Contains("shorter tag", exception.Message);
    }

    [Fact]
    public void TooManyTags_SaysToPassFewer()
    {
        var tags = new string[33];
        for (var i = 0; i < tags.Length; i++) tags[i] = "t" + i;

        var exception = Assert.Throws<ArgumentException>(() => TagKeys.Validate(tags));

        Assert.Contains("Pass fewer tags", exception.Message);
    }

    [Fact]
    public void PastAbsoluteExpiration_GivesAValidExample()
    {
        var options = new DistributedCacheEntryOptions { AbsoluteExpiration = Now.AddMinutes(-1) };

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => EntryExpiry.ForWrite(options, Now));

        Assert.Contains("DateTimeOffset.UtcNow.AddMinutes(5)", exception.Message);
    }

    [Fact]
    public async Task UsingADisposedConnection_SaysTheProviderWasDisposed()
    {
        var connection = new ValkeyConnection(ConfigurationOptions.Parse("localhost:6379"));
        connection.Dispose();

        var exception = await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.GetDatabaseAsync(default));

        Assert.Contains("service provider was disposed", exception.Message);
    }
}
