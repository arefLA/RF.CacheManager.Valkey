using Microsoft.Extensions.Caching.Distributed;
using RF.CacheManager.Valkey.Extensions;
using RF.CacheManager.Valkey.Interfaces;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddValkeyCacheManager(builder.Configuration["Valkey"] ?? "localhost:6379",
    o => o.InstanceName = "sample:");
var app = builder.Build();

app.MapGet("/", () => "RF.CacheManager.Valkey sample");

// POST /users/1 saves a profile and an order list under the tag "user:1"; DELETE /users/1 removes both.
app.MapPost("/users/{id:int}", async (int id, IValkeyTagCache<Profile> profiles, IValkeyTagCache<Orders> orders) =>
{
    var options = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30) };
    await profiles.SetAsync($"user:{id}:profile", new Profile($"User {id}"), options, [$"user:{id}"]);
    await orders.SetAsync($"user:{id}:orders", new Orders([1, 2, 3]), options, [$"user:{id}", "orders"]);
    return Results.Ok();
});

app.MapDelete("/users/{id:int}", async (int id, IValkeyTagCache<Profile> cache)
    => Results.Ok(new { removed = await cache.EvictByTagAsync($"user:{id}") }));

app.MapGet("/users/{id:int}", async (int id, IValkeyCacheManager<Profile> cache)
    => await cache.GetAsync($"user:{id}:profile") is { } profile ? Results.Ok(profile) : Results.NotFound());

app.Run();

public record Profile(string Name);
public record Orders(int[] Ids);
