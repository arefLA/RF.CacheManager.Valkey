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
        Exception? exception;
        try
        {
            var cache = provider.GetRequiredService<IValkeyCacheManager<Person>>();
            await cache.SetAsync("k", new Person { Id = 1 });
            await cache.RemoveAsync("k"); // leave no key behind on the shared server
        }
        finally
        {
            // Always close the client, even when the use above fails.
            exception = Record.Exception(provider.Dispose);
        }

        Assert.Null(exception);
    }

    [IntegrationFact]
    public async Task SyncDispose_ThenUse_ThrowsObjectDisposed()
    {
        var connection = NewConnection();
        await connection.GetDatabaseAsync(default);

        connection.Dispose();

        // Not checked: using a database handed out earlier. Glide 1.2.0 crashes the whole process on a closed client.
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.GetDatabaseAsync(default));
    }

    [IntegrationFact]
    public async Task DisposeTwice_SyncFirst_DoesNotThrow()
    {
        var connection = NewConnection();
        await connection.GetDatabaseAsync(default);

        var exception = await Record.ExceptionAsync(async () =>
        {
            connection.Dispose();
            connection.Dispose();
            await connection.DisposeAsync();
        });

        Assert.Null(exception);
    }

    [IntegrationFact]
    public async Task DisposeTwice_AsyncFirst_DoesNotThrow()
    {
        var connection = NewConnection();
        await connection.GetDatabaseAsync(default);

        var exception = await Record.ExceptionAsync(async () =>
        {
            await connection.DisposeAsync();
            await connection.DisposeAsync();
            connection.Dispose();
        });

        Assert.Null(exception);
    }
}
