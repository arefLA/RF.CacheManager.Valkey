using System.Threading;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using RF.CacheManager.Valkey.Services;
using RF.CacheManager.Valkey.Tests.Fakers;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

public class ValkeyCacheManagerTests
{
    private readonly FakeEntryStore _store = new();
    private readonly ValkeyCacheManagerOptions _options = new();
    private readonly CapturingLogger<ValkeyCacheManager<Person>> _logger = new();

    private ValkeyCacheManager<Person> Cache() => new(_store, _options, _logger);

    private static byte[] Bytes(string json) => Encoding.UTF8.GetBytes(json);

    [Fact]
    public async Task SetThenGet_RoundTrips()
    {
        var cache = Cache();

        await cache.SetAsync("k", new Person { Id = 7, Name = "Ada" });
        var read = await cache.GetAsync("k");

        Assert.Equal(7, read?.Id);
        Assert.Equal("Ada", read?.Name);
    }

    [Fact]
    public async Task Get_Miss_ReturnsNull()
        => Assert.Null(await Cache().GetAsync("missing"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task BlankKey_EveryMethodThrowsArgumentException(string? key)
    {
        var cache = Cache();
        var person = new Person();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.GetAsync(key!));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.SetAsync(key!, person));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.SetAsync(key!, person, new DistributedCacheEntryOptions()));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.RefreshAsync(key!));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.RemoveAsync(key!));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.GetOrSetAsync(key!, _ => Task.FromResult(person)));
    }

    [Fact]
    public async Task Set_UsesDefaultOptions_WhenNoneGiven()
    {
        var defaults = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) };
        _options.DefaultCacheOptions = defaults;

        await Cache().SetAsync("k", new Person());

        Assert.Same(defaults, _store.LastOptions["k"]);
    }

    [Fact]
    public async Task Set_ExplicitOptions_WinOverDefaults()
    {
        _options.DefaultCacheOptions = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) };
        var explicitOptions = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(9) };

        await Cache().SetAsync("k", new Person(), explicitOptions);

        Assert.Same(explicitOptions, _store.LastOptions["k"]);
    }

    [Fact]
    public async Task TypicalUse_RemoveAndRefreshReturnBool_ThroughTheInterface()
    {
        Interfaces.IValkeyCacheManager<Person> cache = Cache();

        await cache.SetAsync("k", new Person { Id = 1 });

        bool refreshed = await cache.RefreshAsync("k");
        bool removed = await cache.RemoveAsync("k");
        bool removedAgain = await cache.RemoveAsync("k");

        Assert.True(refreshed);
        Assert.True(removed);
        Assert.False(removedAgain);
    }

    [Fact]
    public async Task Remove_DeletesEntry_ReturnsTrueThenFalse()
    {
        var cache = Cache();
        await cache.SetAsync("k", new Person());

        Assert.True(await cache.RemoveAsync("k"));
        Assert.False(await cache.RemoveAsync("k"));

        Assert.Null(await cache.GetAsync("k"));
    }

    [Fact]
    public async Task Refresh_MissingKey_ReturnsFalse_ExistingTrue()
    {
        var cache = Cache();
        Assert.False(await cache.RefreshAsync("k"));

        await cache.SetAsync("k", new Person());

        Assert.True(await cache.RefreshAsync("k"));
    }

    [Fact]
    public async Task GetOrSet_Miss_CallsFactoryOnceAndStores()
    {
        var cache = Cache();
        var calls = 0;

        var first = await cache.GetOrSetAsync("k", _ => { calls++; return Task.FromResult(new Person { Id = 3 }); });
        var second = await cache.GetOrSetAsync("k", _ => { calls++; return Task.FromResult(new Person { Id = 4 }); });

        Assert.Equal(1, calls);
        Assert.Equal(3, first.Id);
        Assert.Equal(3, second.Id);
    }

    [Fact]
    public async Task Set_NullOptions_UseTheDefaults_LikeNoOptions()
    {
        var defaults = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) };
        _options.DefaultCacheOptions = defaults;

        await Cache().SetAsync("plain", new Person { Id = 1 });
        await Cache().SetAsync("explicit-null", new Person { Id = 2 }, options: null);

        Assert.Same(defaults, _store.LastOptions["plain"]);
        Assert.Same(defaults, _store.LastOptions["explicit-null"]);
    }

    [Fact]
    public async Task Set_ExplicitOptions_WinOverDefaults_AndTheTokenIsPassedByName()
    {
        _options.DefaultCacheOptions = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) };
        var explicitOptions = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(9) };
        using var cts = new CancellationTokenSource();

        await Cache().SetAsync("k", new Person { Id = 1 }, explicitOptions, cts.Token);
        await Cache().SetAsync("t", new Person { Id = 2 }, cancellationToken: cts.Token);

        Assert.Same(explicitOptions, _store.LastOptions["k"]);
        Assert.Same(_options.DefaultCacheOptions, _store.LastOptions["t"]);
    }

    [Fact]
    public async Task GetOrSet_UsesDefaultOptions_WhenNoneGiven()
    {
        var defaults = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) };
        _options.DefaultCacheOptions = defaults;

        await Cache().GetOrSetAsync("k", _ => Task.FromResult(new Person { Id = 1 }));

        Assert.Same(defaults, _store.LastOptions["k"]);
    }

    [Fact]
    public async Task GetOrSet_ExplicitOptions_WinOverDefaults()
    {
        _options.DefaultCacheOptions = new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5) };
        var explicitOptions = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(9) };

        await Cache().GetOrSetAsync("k", _ => Task.FromResult(new Person { Id = 1 }), explicitOptions);

        Assert.Same(explicitOptions, _store.LastOptions["k"]);
    }

    [Fact]
    public async Task Set_NullEntity_Throws_AndStoresNothing()
    {
        var cache = Cache();

        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.SetAsync("k", null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            cache.SetAsync("k", null!, new DistributedCacheEntryOptions()));

        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task GetOrSet_ExpiredDefaultOptions_ThrowsBeforeCallingFactory()
    {
        _options.DefaultCacheOptions = new DistributedCacheEntryOptions
        {
            AbsoluteExpiration = DateTimeOffset.UtcNow.AddHours(-1)
        };
        var calls = 0;

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Cache().GetOrSetAsync("k", _ => { calls++; return Task.FromResult(new Person()); }));

        Assert.Equal(0, calls);
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task GetOrSet_InvalidExplicitOptions_ThrowsBeforeCallingFactory()
    {
        var options = new DistributedCacheEntryOptions { AbsoluteExpiration = DateTimeOffset.UtcNow.AddHours(-1) };
        var calls = 0;

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Cache().GetOrSetAsync("k", _ => { calls++; return Task.FromResult(new Person()); }, options));

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GetOrSet_InvalidOptions_OnCacheHit_StillReturnsTheCachedValue()
    {
        var cache = Cache();
        await cache.SetAsync("k", new Person { Id = 9 });
        var calls = 0;
        var bad = new DistributedCacheEntryOptions { AbsoluteExpiration = DateTimeOffset.UtcNow.AddHours(-1) };

        var result = await cache.GetOrSetAsync("k", _ => { calls++; return Task.FromResult(new Person()); }, bad);

        Assert.Equal(9, result.Id);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GetOrSet_NullFromFactory_IsReturnedAndNotStored()
    {
        var result = await Cache().GetOrSetAsync<Person?>("k", _ => Task.FromResult<Person?>(null));

        Assert.Null(result);
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task GetOrSet_CachedValueOfAnotherType_Throws()
    {
        var cache = new ValkeyCacheManager<Member>(_store, _options);
        await cache.SetAsync("k", new Member { Id = 1 }); // a plain Member, no type name stored

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => cache.GetOrSetAsync("k", _ => Task.FromResult(new Employee { Id = 2 })));

        Assert.Contains("Member", exception.Message);
        Assert.Contains("Employee", exception.Message);
    }

    // --- WEAK-5: corrupt data is reported, still a miss ---

    [Fact]
    public async Task CorruptData_ReturnsNull_AndLogsWarningWithKeyButNotData()
    {
        _store.Entries["k"] = Bytes("""{"Id":"hunter2"}""");

        var result = await Cache().GetAsync("k");

        Assert.Null(result);
        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("'k'", entry.Message);
        Assert.DoesNotContain("hunter2", entry.Message);
        Assert.Null(entry.Exception); // the exception message can quote data
    }

    [Fact]
    public async Task CorruptData_SyntaxError_LogMessageDoesNotQuoteTheData()
    {
        _store.Entries["k"] = Bytes("""{"Id":1,"Name":"secret""");

        Assert.Null(await Cache().GetAsync("k"));

        Assert.DoesNotContain("secret", Assert.Single(_logger.Entries).Message);
    }

    [Fact]
    public async Task CorruptData_CallsOnDeserializationError()
    {
        (string Key, Exception Error)? seen = null;
        _options.OnDeserializationError = (key, error) => seen = (key, error);
        _store.Entries["k"] = Bytes("not json");

        Assert.Null(await Cache().GetAsync("k"));

        Assert.Equal("k", seen?.Key);
        Assert.IsAssignableFrom<JsonException>(seen?.Error);
    }

    [Fact]
    public async Task CorruptData_NoLogger_NoCallback_StillAMiss()
    {
        _store.Entries["k"] = Bytes("not json");
        var cache = new ValkeyCacheManager<Person>(_store, _options); // no logger

        Assert.Null(await cache.GetAsync("k"));
    }

    [Fact]
    public async Task CorruptData_ThrowingCallback_DoesNotBreakTheRead_AndIsLogged()
    {
        _options.OnDeserializationError = (_, _) => throw new InvalidOperationException("boom");
        _store.Entries["k"] = Bytes("not json");

        Assert.Null(await Cache().GetAsync("k"));

        Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Error && e.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task GetOrSet_CorruptData_CallsFactoryAndOverwrites()
    {
        _store.Entries["k"] = Bytes("not json");
        var cache = Cache();

        var result = await cache.GetOrSetAsync("k", _ => Task.FromResult(new Person { Id = 9 }));

        Assert.Equal(9, result.Id);
        Assert.Equal(9, (await cache.GetAsync("k"))?.Id);
    }

    // --- subclass data loss (parity with CacheManager.Redis 2.4.0) ---

    [Fact]
    public async Task GetOrSet_SubclassWithoutTypeName_ThrowsBeforeCalling()
    {
        var cache = new ValkeyCacheManager<Animal>(_store, _options);
        var called = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetOrSetAsync<Dog>("k", _ =>
        {
            called = true;
            return Task.FromResult(new Dog());
        }));

        Assert.False(called);
    }

    [Fact]
    public async Task GetOrSet_SubclassWithTypeName_RoundTripsAsSubclass()
    {
        var cache = new ValkeyCacheManager<Member>(_store, _options);

        var stored = await cache.GetOrSetAsync("k", _ => Task.FromResult(new Employee { Id = 1, Department = "R&D" }));
        var again = await cache.GetOrSetAsync("k", _ => Task.FromResult(new Employee()));

        Assert.Equal("R&D", stored.Department);
        Assert.Equal("R&D", again.Department);
    }

    [Fact]
    public async Task Set_SubclassWithoutTypeName_ThrowsOnlyWhenOptionIsOn()
    {
        var cache = new ValkeyCacheManager<Animal>(_store, _options);
        await cache.SetAsync("k", new Dog { Name = "Rex" }); // allowed by default: stored as Animal

        _options.ThrowOnSubclassDataLoss = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.SetAsync("k", new Dog()));
    }

    [Fact]
    public async Task SerializerOptions_AreUsed()
    {
        _options.SerializerOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        await Cache().SetAsync("k", new Person { Id = 1, Name = "Ada" });

        Assert.Contains("\"name\"", Encoding.UTF8.GetString(_store.Entries["k"]));
    }

    [Fact]
    public async Task DataLossCheck_DoesNotLockTheAppsSerializerOptions()
    {
        var serializerOptions = new JsonSerializerOptions();
        _options.SerializerOptions = serializerOptions;
        _options.ThrowOnSubclassDataLoss = true;
        var cache = new ValkeyCacheManager<Animal>(_store, _options);

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.SetAsync("k", new Dog()));

        Assert.False(serializerOptions.IsReadOnly);
        serializerOptions.Converters.Add(new AnimalNameConverter()); // would throw if the library had locked the options
    }

    [Fact]
    public async Task DataLossCheck_SeesAConverterAddedAfterTheFirstCheck()
    {
        var serializerOptions = new JsonSerializerOptions();
        _options.SerializerOptions = serializerOptions;
        _options.ThrowOnSubclassDataLoss = true;
        var cache = new ValkeyCacheManager<Animal>(_store, _options);
        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.SetAsync("k", new Dog()));

        // A converter writes the whole value itself, so there is no member-by-member loss to check for.
        serializerOptions.Converters.Add(new AnimalNameConverter());

        await cache.SetAsync("k", new Dog { Name = "Rex" });
        Assert.Equal("\"Rex\"", Encoding.UTF8.GetString(_store.Entries["k"]));
    }

    [Fact]
    public async Task DataLossCheck_WorksOnOptionsTheSerializerAlreadyLocked()
    {
        var serializerOptions = new JsonSerializerOptions();
        _options.SerializerOptions = serializerOptions;
        _options.ThrowOnSubclassDataLoss = true;
        var cache = new ValkeyCacheManager<Animal>(_store, _options);
        await cache.SetAsync("k", new Animal { Name = "Tom" }); // the serializer locks the options here

        Assert.True(serializerOptions.IsReadOnly);
        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.SetAsync("k", new Dog()));
    }

    [Fact]
    public async Task GetOrSet_SubclassCheck_DoesNotLockTheAppsSerializerOptions()
    {
        var serializerOptions = new JsonSerializerOptions();
        _options.SerializerOptions = serializerOptions;
        var cache = new ValkeyCacheManager<Animal>(_store, _options);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => cache.GetOrSetAsync("k", _ => Task.FromResult(new Dog()))); // Dog has no type name on Animal

        Assert.False(serializerOptions.IsReadOnly);
    }

    [Fact]
    public async Task GetOrSet_SubclassCheck_UsesTheAppsResolver()
    {
        // Member lists Employee with a type name through its attribute. An app resolver that drops it must be honoured by the check.
        var serializerOptions = new JsonSerializerOptions
        {
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
            {
                Modifiers = { typeInfo => { if (typeInfo.Type == typeof(Member)) typeInfo.PolymorphismOptions = null; } }
            }
        };
        _options.SerializerOptions = serializerOptions;
        var cache = new ValkeyCacheManager<Member>(_store, _options);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => cache.GetOrSetAsync("k", _ => Task.FromResult(new Employee { Id = 2 })));
    }

    [Fact]
    public async Task GetOrSet_SubclassWithTypeName_PassesTheCheck()
    {
        var serializerOptions = new JsonSerializerOptions();
        _options.SerializerOptions = serializerOptions;
        var cache = new ValkeyCacheManager<Member>(_store, _options);

        // The check passes and the serializer then locks the options, as it always did.
        var result = await cache.GetOrSetAsync("k", _ => Task.FromResult(new Employee { Id = 2 }));

        Assert.Equal(2, result.Id);
        Assert.Contains("employee", Encoding.UTF8.GetString(_store.Entries["k"]));
    }

    [Fact]
    public async Task GetOrSet_SubclassCheck_StillPassesWhenTheFactoryKeepsReturningNull()
    {
        // Own options, so the recorded pass doesn't leak into other tests through the shared default options.
        _options.SerializerOptions = new JsonSerializerOptions();
        var cache = new ValkeyCacheManager<Member>(_store, _options);

        var first = await cache.GetOrSetAsync<Employee>("k", _ => Task.FromResult<Employee>(null!));
        var second = await cache.GetOrSetAsync<Employee>("k", _ => Task.FromResult<Employee>(null!));

        Assert.Null(first);
        Assert.Null(second);
    }

    [Fact]
    public async Task GetOrSet_SubclassCheck_FailureIsNotRemembered()
    {
        var cache = new ValkeyCacheManager<Animal>(_store, _options);

        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => cache.GetOrSetAsync<Dog>("k", _ => Task.FromResult<Dog>(null!)));
    }

    [Fact]
    public async Task GetOrSet_SubclassCheck_PassOnLockedOptionsStaysPassed()
    {
        var serializerOptions = new JsonSerializerOptions();
        _options.SerializerOptions = serializerOptions;
        var cache = new ValkeyCacheManager<Member>(_store, _options);
        await cache.SetAsync("m", new Member { Id = 1 }); // the serializer locks the options here
        Assert.True(serializerOptions.IsReadOnly);

        await cache.GetOrSetAsync<Employee>("k", _ => Task.FromResult<Employee>(null!));
        var result = await cache.GetOrSetAsync("k", _ => Task.FromResult(new Employee { Id = 2 }));

        Assert.Equal(2, result.Id);
    }

    [Fact]
    public async Task GetOrSet_SubclassCheck_PassIsRemembered_AcrossCallsAndManagers_WhileTheOptionsStayOpen()
    {
        var checks = 0;
        _options.SerializerOptions = new JsonSerializerOptions
        {
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
            {
                Modifiers = { typeInfo => { if (typeInfo.Type == typeof(Member)) checks++; } }
            }
        };

        // A null result never locks the options. A new manager stands for a new request scope.
        await new ValkeyCacheManager<Member>(_store, _options)
            .GetOrSetAsync<Employee>("k", _ => Task.FromResult<Employee>(null!));
        var second = new ValkeyCacheManager<Member>(_store, _options);
        await second.GetOrSetAsync<Employee>("k", _ => Task.FromResult<Employee>(null!));
        await second.GetOrSetAsync<Employee>("k", _ => Task.FromResult<Employee>(null!));

        Assert.Equal(1, checks);
    }

    [Fact]
    public async Task GetOrSet_SubclassCheck_WorksWithACombinedResolver()
    {
        _options.SerializerOptions = new JsonSerializerOptions
        {
            TypeInfoResolver = System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.Combine(
                new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver())
        };
        var cache = new ValkeyCacheManager<Member>(_store, _options);

        var result = await cache.GetOrSetAsync("k", _ => Task.FromResult(new Employee { Id = 2 }));

        Assert.Equal(2, result.Id);
    }

    [Fact]
    public async Task DataLossCheck_DoesNotLockTheAppsDefaultResolver()
    {
        var resolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver();
        var serializerOptions = new JsonSerializerOptions { TypeInfoResolver = resolver };
        _options.SerializerOptions = serializerOptions;
        _options.ThrowOnSubclassDataLoss = true;
        var cache = new ValkeyCacheManager<Animal>(_store, _options);

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.SetAsync("k", new Dog()));

        resolver.Modifiers.Add(_ => { }); // would throw if the library had locked the resolver
    }

    private sealed class AnimalNameConverter : System.Text.Json.Serialization.JsonConverter<Animal>
    {
        public override Animal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => new() { Name = reader.GetString() ?? "" };

        public override void Write(Utf8JsonWriter writer, Animal value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.Name);
    }
}
