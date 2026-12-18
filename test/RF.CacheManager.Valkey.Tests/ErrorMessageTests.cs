using System;
using System.Threading.Tasks;
using RF.CacheManager.Valkey.Internal;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

/// <summary>Error messages say how to fix the problem. The public-method cases are in <c>ErrorMessageHintTests</c>.</summary>
public class ErrorMessageTests
{
    [Fact]
    public async Task UsingADisposedConnection_SaysTheProviderWasDisposed()
    {
        var connection = new ValkeyConnection(ConfigurationOptions.Parse("localhost:6379"));
        connection.Dispose();

        var exception = await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.GetDatabaseAsync(default));

        Assert.Contains("service provider was disposed", exception.Message);
    }
}
