using System;
using Xunit;

namespace RF.CacheManager.Valkey.Tests.Integration;

/// <summary>A test that needs a real Valkey server. Skipped unless VALKEY_URL is set, for example <c>localhost:6379</c>.</summary>
public sealed class IntegrationFactAttribute : FactAttribute
{
    public static string? Url => Environment.GetEnvironmentVariable("VALKEY_URL");

    public IntegrationFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Url))
            Skip = "Set VALKEY_URL (for example localhost:6379) to run tests against a real Valkey server.";
    }
}
