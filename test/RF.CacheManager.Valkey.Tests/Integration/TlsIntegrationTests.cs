using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using RF.CacheManager.Valkey.Extensions;
using RF.CacheManager.Valkey.Interfaces;
using RF.CacheManager.Valkey.Tests.Fakers;
using Valkey.Glide;
using Xunit;

namespace RF.CacheManager.Valkey.Tests.Integration;

/// <summary>
/// A server with a private CA. The CA is trusted here, in the test, with <c>TrustIssuer</c>: the library has no setting
/// that turns certificate checks off.
/// </summary>
public class TlsIntegrationTests
{
    private static ServiceProvider Provider(bool trustCa, string? extraKeywords = null)
    {
        var configuration = ConfigurationOptions.Parse(
            (Servers.TlsUrl ?? Servers.Placeholder) + ",ssl=true" + extraKeywords);
        if (trustCa) configuration.TrustIssuer(Servers.TlsCa!);

        return new ServiceCollection()
            .AddValkeyCacheManager(configuration, o => o.InstanceName = $"test:{Guid.NewGuid():N}:")
            .BuildServiceProvider();
    }

    [TlsIntegrationFact]
    public async Task SetAndGet_OverTls_RoundTrips()
    {
        await using var provider = Provider(trustCa: true);
        var cache = provider.GetRequiredService<IValkeyCacheManager<Person>>();

        await cache.SetAsync("p", new Person { Id = 7, Name = "Ada" });

        var person = await cache.GetAsync("p");
        Assert.Equal(7, person!.Id);
        Assert.Null(await cache.GetAsync("missing"));
    }

    [TlsIntegrationFact]
    public async Task TaggedWriteAndEvict_OverTls_RemovesTheEntry()
    {
        await using var provider = Provider(trustCa: true);
        var cache = provider.GetRequiredService<IValkeyCacheManager<Person>>();
        var tags = provider.GetRequiredService<IValkeyTagCache<Person>>();

        await tags.SetAsync("a", new Person { Id = 1 }, null, ["group"]);
        await tags.SetAsync("b", new Person { Id = 2 }, null, ["group"]);

        Assert.Equal(2, await tags.EvictByTagAsync("group"));
        Assert.Null(await cache.GetAsync("a"));
        Assert.Null(await cache.GetAsync("b"));
    }

    [TlsIntegrationFact]
    public async Task SlidingRead_OverTls_RunsTheScript()
    {
        await using var provider = Provider(trustCa: true);
        var cache = provider.GetRequiredService<IValkeyCacheManager<Person>>();

        await cache.SetAsync("p", new Person { Id = 1 },
            new Microsoft.Extensions.Caching.Distributed.DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(1) });

        Assert.NotNull(await cache.GetAsync("p"));
        Assert.True(await cache.TryRefreshAsync("p"));
    }

    [TlsIntegrationFact]
    public async Task UntrustedCertificate_FailsToConnect_AndIsNotAccepted()
    {
        await using var provider = Provider(trustCa: false, extraKeywords: ",connectTimeout=2000");
        var cache = provider.GetRequiredService<IValkeyCacheManager<Person>>();

        await Assert.ThrowsAsync<Errors.ConnectionException>(() => cache.GetAsync("p"));
    }
}
