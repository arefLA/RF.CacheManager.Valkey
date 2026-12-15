using System;
using System.Threading;
using System.Threading.Tasks;
using Valkey.Glide;

namespace RF.CacheManager.Valkey.Internal;

/// <summary>One shared Glide client. Connects on first use; a failed connect is retried on the next call.</summary>
internal sealed class ValkeyConnection(ConfigurationOptions configuration) : IAsyncDisposable, IDisposable
{
    private readonly object _lock = new();
    private Task<ConnectionMultiplexer>? _connect;
    private bool _disposed;

    public async Task<IDatabase> GetDatabaseAsync(CancellationToken cancellationToken)
    {
        // Every store call starts here, so a token that is already cancelled stops it before anything is sent.
        cancellationToken.ThrowIfCancellationRequested();

        Task<ConnectionMultiplexer> connect;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connect is null || _connect.IsFaulted || _connect.IsCanceled)
                _connect = ConnectionMultiplexer.ConnectAsync(configuration);
            connect = _connect;
        }

        var multiplexer = await connect.WaitAsync(cancellationToken).ConfigureAwait(false);
        return multiplexer.GetDatabase();
    }

    /// <summary>Sync disposal, so <c>using var provider</c> works. This calls Glide's own sync Dispose, which closes the native client and may block until that is done.</summary>
    public void Dispose() => TakeConnection()?.Dispose();

    public async ValueTask DisposeAsync()
    {
        var multiplexer = TakeConnection();
        if (multiplexer is not null)
            await multiplexer.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Marks this connection disposed (once) and returns the client to close, if one was connected.</summary>
    private ConnectionMultiplexer? TakeConnection()
    {
        lock (_lock)
        {
            if (_disposed) return null;
            _disposed = true;
            return _connect is { IsCompletedSuccessfully: true } ? _connect.Result : null;
        }
    }
}
