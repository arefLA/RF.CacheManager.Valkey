using System;
using System.Threading;
using System.Threading.Tasks;
using Valkey.Glide;

namespace RF.CacheManager.Valkey.Internal;

/// <summary>One shared Glide client. Connects on first use; a failed connect is retried on the next call.</summary>
internal sealed class ValkeyConnection(ConfigurationOptions configuration) : IAsyncDisposable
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

    public async ValueTask DisposeAsync()
    {
        Task<ConnectionMultiplexer>? connect;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            connect = _connect;
        }

        if (connect is { IsCompletedSuccessfully: true })
            await connect.Result.DisposeAsync().ConfigureAwait(false);
    }
}
