using Xunit;

namespace RF.CacheManager.Valkey.Tests;

public class SmokeTests
{
    [Fact]
    public void LibraryAssembly_Loads()
    {
        var assembly = System.Reflection.Assembly.Load("RF.CacheManager.Valkey");

        Assert.Equal("RF.CacheManager.Valkey", assembly.GetName().Name);
    }
}
