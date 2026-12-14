var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/", () => "RF.CacheManager.Valkey sample");

app.Run();
