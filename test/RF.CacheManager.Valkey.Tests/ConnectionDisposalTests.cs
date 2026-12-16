using System;
using System.Linq;
using System.Threading;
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

    // F-11 / F-15: the connect is controlled by the test, so no server is needed.
    private static (ValkeyConnection Connection, TaskCompletionSource<ConnectionMultiplexer> Connect) NewPendingConnection()
    {
        var connect = new TaskCompletionSource<ConnectionMultiplexer>(TaskCreationOptions.RunContinuationsAsynchronously);
        return (new ValkeyConnection(() => connect.Task), connect);
    }

    [Fact]
    public async Task GetDatabase_DisposedDuringPendingConnect_ThrowsObjectDisposed_WhenTheConnectFails()
    {
        var (connection, connect) = NewPendingConnection();
        var waiting = connection.GetDatabaseAsync(default);

        connection.Dispose();
        connect.SetException(new InvalidOperationException("connect failed"));

        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
    }

    [Fact]
    public async Task GetDatabase_DisposedAsyncDuringPendingConnect_ThrowsObjectDisposed()
    {
        var (connection, connect) = NewPendingConnection();
        var waiting = connection.GetDatabaseAsync(default);

        var disposing = connection.DisposeAsync().AsTask();
        connect.SetException(new InvalidOperationException("connect failed"));

        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
        await disposing; // a failed connect leaves nothing to close and is not an error
    }

    [Fact]
    public async Task Dispose_DuringPendingConnect_DoesNotWaitForTheConnect()
    {
        var (connection, connect) = NewPendingConnection();
        var waiting = connection.GetDatabaseAsync(default);

        var dispose = Task.Run(connection.Dispose);

        Assert.Same(dispose, await Task.WhenAny(dispose, Task.Delay(TimeSpan.FromSeconds(5))));
        connect.SetCanceled();
        await Assert.ThrowsAnyAsync<Exception>(() => waiting);
    }

    [Fact]
    public async Task FailedConnect_IsStillRetriedOnTheNextCall()
    {
        var attempts = 0;
        var connection = new ValkeyConnection(() =>
        {
            attempts++;
            return Task.FromException<ConnectionMultiplexer>(new InvalidOperationException("down"));
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.GetDatabaseAsync(default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.GetDatabaseAsync(default));

        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task GetDatabase_CancelledWhileConnecting_ThrowsOperationCanceled_NotObjectDisposed()
    {
        var (connection, connect) = NewPendingConnection();
        using var cts = new CancellationTokenSource();
        var waiting = connection.GetDatabaseAsync(cts.Token);

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        connect.SetCanceled();
    }

    [Fact]
    public async Task GetDatabase_CancelledWhileConnecting_KeepsTheRunningConnect_ForTheNextCall()
    {
        var attempts = 0;
        var connect = new TaskCompletionSource<ConnectionMultiplexer>();
        var connection = new ValkeyConnection(() =>
        {
            attempts++;
            return connect.Task;
        });
        using var cts = new CancellationTokenSource();
        var first = connection.GetDatabaseAsync(cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        var second = connection.GetDatabaseAsync(default);

        Assert.Equal(1, attempts);
        Assert.False(second.IsCompleted);
        connect.SetException(new InvalidOperationException("stop"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => second);
    }

    [Fact]
    public async Task ConcurrentCalls_ShareOneConnectAttempt()
    {
        var attempts = 0;
        var connect = new TaskCompletionSource<ConnectionMultiplexer>();
        var connection = new ValkeyConnection(() =>
        {
            Interlocked.Increment(ref attempts);
            return connect.Task;
        });

        var calls = Enumerable.Range(0, 5).Select(_ => connection.GetDatabaseAsync(default)).ToArray();
        connect.SetException(new InvalidOperationException("down"));

        foreach (var call in calls)
            await Assert.ThrowsAsync<InvalidOperationException>(() => call);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task Dispose_AfterAFailedConnect_DoesNotThrow()
    {
        var connection = new ValkeyConnection(() => Task.FromException<ConnectionMultiplexer>(new InvalidOperationException("down")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.GetDatabaseAsync(default));

        var exception = Record.Exception(connection.Dispose);

        Assert.Null(exception);
    }

    [Fact]
    public async Task DisposeAsync_AfterAFailedConnect_DoesNotThrow()
    {
        var connection = new ValkeyConnection(() => Task.FromException<ConnectionMultiplexer>(new InvalidOperationException("down")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.GetDatabaseAsync(default));

        var exception = await Record.ExceptionAsync(() => connection.DisposeAsync().AsTask());

        Assert.Null(exception);
    }

    [Fact]
    public async Task DisposeTwice_DuringPendingConnect_DoesNotThrow()
    {
        var (connection, connect) = NewPendingConnection();
        var waiting = connection.GetDatabaseAsync(default);

        var exception = await Record.ExceptionAsync(async () =>
        {
            connection.Dispose();
            connection.Dispose();
            await connection.DisposeAsync();
        });
        connect.SetException(new InvalidOperationException("down"));

        Assert.Null(exception);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
    }
}
