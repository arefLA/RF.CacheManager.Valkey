using Microsoft.Extensions.Caching.Distributed;
using RF.CacheManager.Valkey.Extensions;
using RF.CacheManager.Valkey.Interfaces;

var builder = WebApplication.CreateBuilder(args);

// One call registers IValkeyCacheManager<T> and IValkeyTagEvictor. The address comes from appsettings.json.
builder.Services.AddValkeyCacheManager(
    builder.Configuration["Valkey"] ?? "localhost:6379",
    options =>
    {
        options.InstanceName = "sample:"; // prefix for every key, so the sample does not touch other data
        options.DefaultCacheOptions = new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10)
        };
    });

var app = builder.Build();

// Set: save a book (uses the default 10 minute expiry). The id in the URL is the one that counts.
app.MapPut("/books/{id}", async (string id, Book book, IValkeyCacheManager<Book> cache) =>
{
    await cache.SetAsync($"book:{id}", book with { Id = id });
    return Results.NoContent();
});

// Get: read it back. GetAsync returns null when the key is not in the cache.
app.MapGet("/books/{id}", async (string id, IValkeyCacheManager<Book> cache) =>
    await cache.GetAsync($"book:{id}") is { } book ? Results.Ok(book) : Results.NotFound());

// Remove: delete one entry. RemoveAsync returns true when something was removed.
app.MapDelete("/books/{id}", async (string id, IValkeyCacheManager<Book> cache) =>
    await cache.RemoveAsync($"book:{id}") ? Results.NoContent() : Results.NotFound());

// Tags: save a few books with the same tag...
app.MapPost("/authors/{author}/books", async (string author, Book[] books, IValkeyCacheManager<Book> cache) =>
{
    // Bad input is a 400. A bad tag would make SetAsync throw, and a null book would crash on book.Id.
    if (!IsValidAuthor(author))
        return Results.BadRequest("The author must not be blank, have spaces at either end, or be longer than 200 characters.");

    // Every book needs its own id, or they would all share the key "book:" and overwrite each other.
    if (books.Any(book => book is null || string.IsNullOrWhiteSpace(book.Id)))
        return Results.BadRequest("Every book needs an id.");

    foreach (var book in books)
        await cache.SetAsync($"book:{book.Id}", book, tags: [$"author:{author}"]);
    return Results.NoContent();
});

// ...then remove all of them in one call.
app.MapDelete("/authors/{author}/books", async (string author, IValkeyTagEvictor evictor) =>
    IsValidAuthor(author)
        ? Results.Ok(new { removed = await evictor.EvictByTagAsync($"author:{author}") })
        : Results.BadRequest("The author must not be blank, have spaces at either end, or be longer than 200 characters."));

app.Run();

// A tag may be at most 256 characters with no space at either end; "author:" takes 7 of those.
static bool IsValidAuthor(string author)
    => !string.IsNullOrWhiteSpace(author) && author == author.Trim() && author.Length <= 200;

public record Book(string Id, string Title);
