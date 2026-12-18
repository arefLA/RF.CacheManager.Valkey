using System;
using System.Threading;
using System.Threading.Tasks;
using Valkey.Glide;

namespace RF.CacheManager.Valkey.Internal;

/// <summary>One shared Glide client. Connects on first use; a failed connect is retried on the next call.</summary>
internal sealed class ValkeyConnection : IAsyncDisposable, IDisposable
{
    private readonly Func<Task<ConnectionMultiplexer>> _connectAsync;
    private readonly object _lock = new();
    private Task<ConnectionMultiplexer>? _connect;
    private volatile bool _disposed;

    public ValkeyConnection(ConfigurationOptions configuration)
        : this(() => ConnectionMultiplexer.ConnectAsync(configuration))
    {
    }

    /// <summary>Lets a test control when the connect finishes.</summary>
    internal ValkeyConnection(Func<Task<ConnectionMultiplexer>> connectAsync) => _connectAsync = connectAsync;

    public async Task<IDatabase> GetDatabaseAsync(CancellationToken cancellationToken)
    {
        // Every store call starts here, so a token that is already cancelled stops it before anything is sent.
        cancellationToken.ThrowIfCancellationRequested();

        Task<ConnectionMultiplexer> connect;
        lock (_lock)
        {
            if (_disposed) throw Disposed();
            if (_connect is null || _connect.IsFaulted || _connect.IsCanceled)
                _connect = _connectAsync();
            connect = _connect;
        }

        ConnectionMultiplexer multiplexer;
        try
        {
            multiplexer = await connect.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (_disposed && !cancellationToken.IsCancellationRequested)
        {
            // Disposed while connecting: say so, not whatever the connect failed with.
            throw Disposed();
        }

        // Dispose may have run while this call waited, and it closes the client the connect produced.
        if (_disposed) throw Disposed();
        return multiplexer.GetDatabase();
    }

    /// <summary>
    /// Sync disposal, so <c>using var provider</c> works. This calls Glide's own sync Dispose, which closes the native client
    /// and may block until that is done. A connect that is still running is not waited for: the client is closed when it finishes.
    /// </summary>
    public void Dispose()
    {
        var connect = TakeConnection();
        if (connect is null) return;

        if (connect.IsCompletedSuccessfully)
            connect.Result.Dispose();
        else if (!connect.IsCompleted)
            connect.ContinueWith(static task =>
            {
                if (task.IsCompletedSuccessfully) task.Result.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Waits for a connect that is still running (Glide's connect timeout limits it), then closes the client.</summary>
    public async ValueTask DisposeAsync()
    {
        var connect = TakeConnection();
        if (connect is null) return;

        ConnectionMultiplexer multiplexer;
        try
        {
            multiplexer = await connect.ConfigureAwait(false);
        }
        catch (Exception)
        {
            return; // The connect failed or was cancelled: there is no client to close.
        }

        await multiplexer.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Marks this connection disposed (once) and returns the connect task, if there was one.</summary>
    private Task<ConnectionMultiplexer>? TakeConnection()
    {
        lock (_lock)
        {
            if (_disposed) return null;
            _disposed = true;
            return _connect;
        }
    }

    private static ObjectDisposedException Disposed() => new(nameof(ValkeyConnection),
        "The Valkey connection was closed because the service provider was disposed. Do not use the cache after the app has started shutting down.");
}
