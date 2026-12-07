using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Storefront.Api.Catalog;
using Storefront.Api.Data;

// Program.cs is the whole startup: "top-level statements" mean no Main method or class to write.
var builder = WebApplication.CreateBuilder(args);

// --- Services (dependency injection): register what controllers can ask for in their constructors ---

builder.Services.AddDbContext<StoreDbContext>(o =>
    o.UseSqlServer(
        builder.Configuration.GetConnectionString("Store"),
        // Lambda and RDS can drop idle connections; retry transient SQL errors instead of failing the request
        sql => sql.EnableRetryOnFailure()));
builder.Services.AddScoped<CatalogService>();

builder.Services
    .AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

// When deployed to AWS Lambda behind an API Gateway HTTP API, requests arrive as Lambda events and this
// turns them into normal ASP.NET Core requests. Anywhere else (dotnet run, tests) it does nothing.
builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);

// The React app calls the API from another origin in production (CloudFront → API Gateway).
// Locally Vite proxies /api, so no CORS is needed there.
var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));

// --- Pipeline: what runs, in order, for each request ---

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    // apply migrations and load the sample catalog on startup, local only.
    // In AWS, migrations run from CI (dotnet ef database update), never on Lambda cold start.
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
    await db.Database.MigrateAsync();
    await SeedData.EnsureSeededAsync(db);
}

app.UseExceptionHandler();
app.UseCors();
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();

/// <summary>Exposed so the integration tests can start the app.</summary>
public partial class Program;
