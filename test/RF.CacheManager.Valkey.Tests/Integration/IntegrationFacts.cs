using System;
using System.Threading.Tasks;
using RF.CacheManager.Valkey.Internal;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests.Integration;

/// <summary>The servers the extra integration tests need. Start them with <c>test/docker/up.sh</c>, which prints the variables.</summary>
internal static class Servers
{
    public static string? TlsUrl => Environment.GetEnvironmentVariable("VALKEY_TLS_URL");
    public static string? TlsCa => Environment.GetEnvironmentVariable("VALKEY_TLS_CA");
    public static string? ClusterUrl => Environment.GetEnvironmentVariable("VALKEY_CLUSTER_URL");
    public static string? RedisUrl => Environment.GetEnvironmentVariable("REDIS_URL");

    /// <summary>Used by skipped tests, so their construction does not fail. Nothing connects to it.</summary>
    public const string Placeholder = "localhost:1";
}

/// <summary>Needs a TLS server (VALKEY_TLS_URL) and the CA file that signed its certificate (VALKEY_TLS_CA).</summary>
public sealed class TlsIntegrationFactAttribute : FactAttribute
{
    public TlsIntegrationFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Servers.TlsUrl) || string.IsNullOrWhiteSpace(Servers.TlsCa))
            Skip = "Set VALKEY_TLS_URL (for example localhost:6390) and VALKEY_TLS_CA (path to the CA file). test/docker/up.sh prints them.";
    }
}

/// <summary>Needs one address of a Valkey cluster (VALKEY_CLUSTER_URL), for example <c>127.0.0.1:7100</c>.</summary>
public sealed class ClusterIntegrationFactAttribute : FactAttribute
{
    public ClusterIntegrationFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Servers.ClusterUrl))
            Skip = "Set VALKEY_CLUSTER_URL (for example 127.0.0.1:7100) to run tests against a Valkey cluster.";
    }
}

/// <summary>Needs a Redis server (REDIS_URL), where Microsoft's Redis cache writes the data the tests read.</summary>
public sealed class RedisCompatFactAttribute : FactAttribute
{
    public RedisCompatFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Servers.RedisUrl))
            Skip = "Set REDIS_URL (for example localhost:6391) to run the CacheManager.Redis compatibility tests.";
    }
}

/// <summary>Like <see cref="IntegrationBase"/>, for a server that needs its own connection settings.</summary>
public abstract class ServerIntegrationBase : IAsyncDisposable
{
    protected string Prefix { get; } = $"test:{Guid.NewGuid():N}:";
    private protected ValkeyConnection Connection { get; }
    private protected ValkeyEntryStore Store { get; }

    protected ServerIntegrationBase(ConfigurationOptions configuration)
    {
        Connection = new ValkeyConnection(configuration);
        Store = new ValkeyEntryStore(Connection, Prefix);
    }

    protected static ConfigurationOptions Parse(string? url)
        => ConfigurationOptions.Parse(string.IsNullOrWhiteSpace(url) ? Servers.Placeholder : url);

    protected async Task<IDatabase> Db() => await Connection.GetDatabaseAsync(default);

    protected string FullKey(string key) => Store.KeyFor(key);

    public async ValueTask DisposeAsync() => await Connection.DisposeAsync();
}
