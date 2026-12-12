using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Storefront.Api.Accounts;
using Storefront.Api.Data;
using Testcontainers.MsSql;

namespace Storefront.Api.Tests;

/// <summary>
/// Starts the API against a real SQL Server in Docker, applies the migrations and loads the
/// sample catalog and the first admin. One instance is shared by every test class in the "api" collection.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AdminEmail = "admin@storefront.test";
    public const string AdminPassword = "admin-password-for-tests";
    public const int ReuseGraceSeconds = 2;
    /// <summary>Signs the webhook events in StripeWebhookTests, as Stripe's endpoint secret would.</summary>
    public const string WebhookSecret = "whsec_test_secret_for_storefront_tests";

    private readonly MsSqlContainer _sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public async Task InitializeAsync()
    {
        await _sql.StartAsync();
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        await db.Database.MigrateAsync();
        await SeedData.EnsureSeededAsync(db);
        await scope.ServiceProvider.GetRequiredService<AdminSeeder>().EnsureAdminAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Store", _sql.GetConnectionString());
        builder.UseSetting("Jwt:SigningKey", "test-signing-key-that-is-at-least-32-characters");
        builder.UseSetting("Jwt:RefreshReuseGraceSeconds", ReuseGraceSeconds.ToString());
        builder.UseSetting("Admin:Email", AdminEmail);
        builder.UseSetting("Admin:Password", AdminPassword);
        builder.UseSetting("Payments:Stripe:WebhookSecret", WebhookSecret);
        builder.UseSetting("Jobs:Enabled", "false"); // BackgroundJobTests call MaintenanceService directly
        // the other tests change the catalog straight in the database and share one IP: no cache and no real limits here;
        // CachingTests and RateLimitTests turn them on in their own hosts
        builder.UseSetting("Caching:CatalogSeconds", "0");
        builder.UseSetting("RateLimits:AuthPerMinute", "100000");
        builder.UseSetting("RateLimits:OrdersPerMinute", "100000");
    }

    /// <summary>A client over https (so Secure cookies are kept) that doesn't store cookies: tests send them by hand.</summary>
    public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = false,
    });

    /// <summary>
    /// Runs the body in a transaction that is rolled back, so nothing it writes stays.
    /// EnableRetryOnFailure only allows our own transaction inside the execution strategy (see TokenService.RotateAsync).
    /// </summary>
    public async Task RolledBack(Func<StoreDbContext, Task> body)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await body(db);
        });
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _sql.DisposeAsync();
    }
}

[CollectionDefinition("api")]
public class ApiCollection : ICollectionFixture<ApiFactory>;
