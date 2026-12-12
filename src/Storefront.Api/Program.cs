using System.Text.Json;
using Azure.Identity;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Storefront.Api.Accounts;
using Storefront.Api.Carts;
using Storefront.Api.Catalog;
using Storefront.Api.Common;
using Storefront.Api.Inventory;
using Storefront.Api.Orders;
using Storefront.Api.Jobs;
using Storefront.Api.Payments;
using Storefront.Api.Data;

// Program.cs is the whole startup: "top-level statements" mean no Main method or class to write.
var builder = WebApplication.CreateBuilder(args);

// On Azure, secrets (Jwt--SigningKey, Payments--Stripe--SecretKey…) come from Key Vault, read with the app's managed
// identity: no password anywhere. "--" in a secret's name becomes ":" in configuration, so IOptions<T> doesn't change.
// Locally KeyVault:Uri isn't set, and user-secrets do the same job.
if (builder.Configuration["KeyVault:Uri"] is { Length: > 0 } vaultUri)
    builder.Configuration.AddAzureKeyVault(new Uri(vaultUri), new DefaultAzureCredential());

// --- Services (dependency injection): register what controllers can ask for in their constructors ---

builder.Services.AddDbContext<StoreDbContext>(o =>
    o.UseSqlServer(
        builder.Configuration.GetConnectionString("Store"),
        // retry transient SQL errors instead of failing the request. On Azure that includes 40613, "database not
        // available", which is what a paused free-tier database answers while it wakes up (up to about a minute)
        sql => sql.EnableRetryOnFailure()));
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<AdminCatalogService>();
builder.Services.AddScoped<InventoryService>();
builder.Services.AddScoped<CartService>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<StripeWebhookService>();

// background work: old guest carts, payments with no order (Jobs/). On by default; tests turn it off
builder.Services.AddOptions<JobsOptions>().BindConfiguration(JobsOptions.Section).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddScoped<MaintenanceService>();
builder.Services.AddHostedService<MaintenanceJob>();

// output caching for the catalog (Common/Caching.cs) and rate limits on sign-in and checkout (Common/RateLimits.cs)
builder.Services.AddOptions<CachingOptions>().BindConfiguration(CachingOptions.Section).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOutputCache(o => o.AddPolicy(CatalogCachePolicy.Name, new CatalogCachePolicy()));
builder.Services.AddStorefrontRateLimits();
builder.Services.AddOptions<CheckoutOptions>().BindConfiguration(CheckoutOptions.Section);
// one interface, one implementation picked here: swapping in Stripe is this line plus a new class.
// Singleton because the fake keeps its charges in memory.
// Payments: the provider comes from configuration. Options are checked at startup (ValidateOnStart), so
// "Stripe" without keys stops the API at boot. The factory lambda picks the implementation each time one is needed.
builder.Services.AddOptions<PaymentsOptions>().BindConfiguration(PaymentsOptions.Section).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<PaymentsOptions>, PaymentsOptionsValidator>();
builder.Services.AddSingleton<FakePaymentGateway>(); // one instance: it remembers its charges in memory
builder.Services.AddHttpClient<StripePaymentGateway>((sp, http) =>
    http.Timeout = TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<PaymentsOptions>>().Value.Stripe.TimeoutSeconds));
builder.Services.AddTransient<IPaymentGateway>(sp => sp.GetRequiredService<IOptions<PaymentsOptions>>().Value.Provider switch
{
    PaymentProvider.Stripe => sp.GetRequiredService<StripePaymentGateway>(),
    _ => sp.GetRequiredService<FakePaymentGateway>(),
});

// Accounts: Identity stores users and roles in SQL Server and does password hashing and lockout.
// AddIdentityCore (not AddIdentity) because we don't want Identity's cookie sign-in; we issue JWTs.
builder.Services
    .AddIdentityCore<AppUser>(o =>
    {
        o.User.RequireUniqueEmail = true;
        // length over complexity rules (NIST SP 800-63B)
        o.Password.RequiredLength = 8;
        o.Password.RequireDigit = false;
        o.Password.RequireLowercase = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<StoreDbContext>();

// Options pattern: the "Jwt" section becomes a typed JwtOptions, checked at startup.
builder.Services.AddOptions<JwtOptions>().BindConfiguration(JwtOptions.Section).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<AdminOptions>().BindConfiguration(AdminOptions.Section);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<AdminSeeder>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
// configured from JwtOptions once the app is built, so tests and Lambda can supply the key through configuration
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
    {
        bearer.MapInboundClaims = false; // keep the JWT's own claim names: "sub", "role"
        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Value.Issuer,
            ValidAudience = jwt.Value.Audience,
            IssuerSigningKey = TokenService.KeyFrom(jwt.Value),
            NameClaimType = "name",
            RoleClaimType = "role",
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    });
builder.Services.AddAuthorization();

builder.Services
    .AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<AppExceptionHandler>();
builder.Services.AddOpenApi();

// readiness: can we reach the database? Liveness (/api/health) deliberately doesn't ask, see below.
builder.Services.AddHealthChecks().AddDbContextCheck<StoreDbContext>();

// On Azure this app serves the React build too, so the page and the API are one origin and CORS is only a
// fallback for a separately hosted frontend. Locally Vite proxies /api.
var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

// --- Pipeline: what runs, in order, for each request ---

var app = builder.Build();

// one-off command: `dotnet Storefront.Api.dll seed-admin` creates the first admin from configuration and exits
if (args.Contains("seed-admin"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AdminSeeder>().EnsureAdminAsync();
    return;
}

// rule 9 of the webhooks spec: without a secret the endpoint is off, which is fine locally but worth a warning
var payments = app.Services.GetRequiredService<IOptions<PaymentsOptions>>().Value;
if (payments.Provider == PaymentProvider.Stripe && !payments.Stripe.WebhooksEnabled)
    app.Logger.LogWarning("Payments:Stripe:WebhookSecret isn't set: POST /api/stripe/webhook is off, so refunds and disputes made in Stripe won't reach orders.");

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    // apply migrations and load the sample catalog and admin on startup, local only.
    // On Azure, migrations and seed-admin run from CI before the new code goes live, never on app start.
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
    await db.Database.MigrateAsync();
    await SeedData.EnsureSeededAsync(db);
    await scope.ServiceProvider.GetRequiredService<AdminSeeder>().EnsureAdminAsync();
}

app.UseExceptionHandler();
// the React build (wwwroot on Azure; absent locally, where Vite serves it). Vite names every asset after its content
// hash, so assets can be cached for a year; index.html names the current assets, so it must never be cached.
var staticFiles = new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers[HeaderNames.CacheControl] =
        ctx.File.Name == "index.html" ? "no-cache" : "public, max-age=31536000, immutable",
};
app.UseStaticFiles(staticFiles);
app.UseCors();
app.UseAuthentication(); // who are you? (reads the Bearer token)
app.UseAuthorization();  // may you do this? ([Authorize] attributes)
app.UseRateLimiter();    // after authentication: the orders limit counts per signed-in customer
app.UseOutputCache();    // after the limiter, so a cached answer still counts against a limit if one applies
app.MapControllers();
// liveness never touches the database: something pinging it every minute would keep the free database awake
// and spend its monthly allowance. Readiness does check it, for CI's smoke test after a deploy.
app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
app.MapHealthChecks("/api/health/ready");
// an unknown /api path is a 404, not the React app; every other path without a file extension is a page of the
// React app (its router decides), so it gets index.html
app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapFallbackToFile("index.html", staticFiles);

app.Run();

/// <summary>Exposed so the integration tests can start the app.</summary>
public partial class Program;
