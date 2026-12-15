using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using RF.CacheManager.Valkey.Extensions;
using RF.CacheManager.Valkey.Interfaces;
using RF.CacheManager.Valkey.Internal;
using RF.CacheManager.Valkey.Tests.Fakers;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests.Integration;

/// <summary>F-12: the provider and the connection can be disposed synchronously, also after the connection was used.</summary>
public class ConnectionDisposalIntegrationTests
{
    private static string Url => IntegrationFactAttribute.Url ?? "localhost:6379";

    private static ValkeyConnection NewConnection() => new(ConfigurationOptions.Parse(Url));

    [IntegrationFact]
    public async Task SyncProviderDispose_AfterUse_DoesNotThrow()
    {
        var provider = new ServiceCollection()
            .AddValkeyCacheManager(Url, o => o.InstanceName = $"test:{Guid.NewGuid():N}:")
            .BuildServiceProvider();
        var cache = provider.GetRequiredService<IValkeyCacheManager<Person>>();
        await cache.SetAsync("k", new Person { Id = 1 });

        var exception = Record.Exception(provider.Dispose);

        Assert.Null(exception);
    }

    [IntegrationFact]
    public async Task SyncDispose_ThenUse_ThrowsObjectDisposed()
    {
        var connection = NewConnection();
        await connection.GetDatabaseAsync(default);

        connection.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.GetDatabaseAsync(default));
    }

    [IntegrationFact]
    public async Task DisposeTwice_InAnyOrder_DoesNotThrow()
    {
        var connection = NewConnection();
        await connection.GetDatabaseAsync(default);

        connection.Dispose();
        connection.Dispose();
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task Dispose_WhenNeverConnected_DoesNotThrow()
    {
        NewConnection().Dispose();
        await NewConnection().DisposeAsync();
    }
}
