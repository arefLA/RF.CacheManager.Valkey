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

        // Not checked: using a database handed out earlier. Glide 1.2.0 crashed the whole process on a closed client (not re-checked on 1.3.0).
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

    // F-11 / F-15: the connect is slowed down so Dispose runs while it is still pending. Glide's IsConnected stays true after
    // Dispose, so closure is checked on the server: the client's unique name must disappear from CLIENT LIST.
    private static async Task<bool> ServerSeesClient(IDatabase observer, string name)
        => (await observer.ExecuteAsync("CLIENT", "LIST")).ToString()!.Contains($"name={name} ");

    private static async Task<bool> WaitUntilGone(IDatabase observer, string name)
    {
        for (var i = 0; i < 100; i++)
        {
            if (!await ServerSeesClient(observer, name)) return true;
            await Task.Delay(50);
        }
        return false;
    }

    [IntegrationFact]
    public async Task GetDatabase_DisposedWhileConnecting_ThrowsObjectDisposed_AndClosesTheNewClient()
    {
        await using var observerConnection = NewConnection();
        var observer = await observerConnection.GetDatabaseAsync(default);
        var name = $"f11-{Guid.NewGuid():N}";
        var release = new TaskCompletionSource();
        var connection = new ValkeyConnection(async () =>
        {
            await release.Task;
            var configuration = ConfigurationOptions.Parse(Url);
            configuration.ClientName = name;
            return await ConnectionMultiplexer.ConnectAsync(configuration);
        });

        var waiting = connection.GetDatabaseAsync(default);
        connection.Dispose();
        release.SetResult();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
        Assert.True(await WaitUntilGone(observer, name), "The client that connected after Dispose was left open.");
    }

    [IntegrationFact]
    public async Task DisposeAsync_WhileConnecting_WaitsAndClosesTheClient()
    {
        await using var observerConnection = NewConnection();
        var observer = await observerConnection.GetDatabaseAsync(default);
        var name = $"f11-{Guid.NewGuid():N}";
        var release = new TaskCompletionSource();
        var connection = new ValkeyConnection(async () =>
        {
            await release.Task;
            var configuration = ConfigurationOptions.Parse(Url);
            configuration.ClientName = name;
            return await ConnectionMultiplexer.ConnectAsync(configuration);
        });

        var waiting = connection.GetDatabaseAsync(default);
        var disposing = connection.DisposeAsync().AsTask();
        release.SetResult();

        await disposing;
        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
        Assert.True(await WaitUntilGone(observer, name), "The client that connected during DisposeAsync was left open.");
    }
}
