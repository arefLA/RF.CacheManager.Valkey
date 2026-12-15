using RF.CacheManager.Valkey.Interfaces;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

public class SmokeTests
{
    [Fact]
    public void LibraryAssembly_Loads()
    {
        // Naming a public type proves the library assembly is the one under test.
        Assert.Equal("RF.CacheManager.Valkey", typeof(IValkeyCacheManager<>).Assembly.GetName().Name);
    }

    [Fact]
    public void GlideNativeLibrary_Loads()
    {
        // Logger.SetLoggerConfig calls into Glide's native library, so this fails if the native binary
        // is missing or does not match this OS and CPU. No server is needed.
        var exception = Record.Exception(() => global::Valkey.Glide.Logger.SetLoggerConfig(global::Valkey.Glide.Level.Warn));

        Assert.Null(exception);
    }
}
