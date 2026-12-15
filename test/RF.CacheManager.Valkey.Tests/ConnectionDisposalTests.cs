using System;
using System.Threading.Tasks;
using RF.CacheManager.Valkey.Internal;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

/// <summary>F-12: disposing a connection that never connected needs no server.</summary>
public class ConnectionDisposalTests
{
    private static ValkeyConnection NewConnection() => new(ConfigurationOptions.Parse("localhost:6379"));

    [Fact]
    public void Dispose_WhenNeverConnected_DoesNotThrow()
    {
        var exception = Record.Exception(NewConnection().Dispose);

        Assert.Null(exception);
    }

    [Fact]
    public async Task DisposeAsync_WhenNeverConnected_DoesNotThrow()
    {
        var exception = await Record.ExceptionAsync(() => NewConnection().DisposeAsync().AsTask());

        Assert.Null(exception);
    }

    [Fact]
    public async Task Dispose_ThenGetDatabase_ThrowsObjectDisposed()
    {
        var connection = NewConnection();
        connection.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.GetDatabaseAsync(default));
    }
}
