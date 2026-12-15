using System;
using System.Threading.Tasks;
using RF.CacheManager.Valkey.Internal;
using Valkey.Glide;

namespace RF.CacheManager.Valkey.Tests.Integration;

/// <summary>Each test class instance gets its own key prefix, so tests do not touch each other's keys.</summary>
public abstract class IntegrationBase : IAsyncDisposable
{
    protected string Prefix { get; } = $"test:{Guid.NewGuid():N}:";
    private protected ValkeyConnection Connection { get; }
    private protected ValkeyEntryStore Store { get; }

    protected IntegrationBase()
    {
        var url = IntegrationFactAttribute.Url;
        // The tests are skipped when there is no URL; this keeps construction safe for skipped tests.
        Connection = new ValkeyConnection(ConfigurationOptions.Parse(string.IsNullOrWhiteSpace(url) ? "localhost:6379" : url));
        Store = new ValkeyEntryStore(Connection, Prefix);
    }

    protected async Task<IDatabase> Db() => await Connection.GetDatabaseAsync(default);

    protected string FullKey(string key) => Store.KeyFor(key);

    public async ValueTask DisposeAsync() => await Connection.DisposeAsync();
}
