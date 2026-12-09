using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Storefront.Api.Accounts;
using Storefront.Api.Carts;
using Storefront.Api.Catalog;
using Storefront.Api.Common;
using Storefront.Api.Inventory;
using Storefront.Api.Orders;
using Storefront.Api.Payments;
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
builder.Services.AddScoped<AdminCatalogService>();
builder.Services.AddScoped<InventoryService>();
builder.Services.AddScoped<CartService>();
builder.Services.AddScoped<OrderService>();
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

// When deployed to AWS Lambda behind an API Gateway HTTP API, requests arrive as Lambda events and this
// turns them into normal ASP.NET Core requests. Anywhere else (dotnet run, tests) it does nothing.
builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);

// In production CloudFront serves the app and the API from one origin, so CORS is only a fallback
// for a separately hosted frontend. Locally Vite proxies /api.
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

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    // apply migrations and load the sample catalog and admin on startup, local only.
    // In AWS, migrations and seed-admin run from CI, never on Lambda cold start.
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
    await db.Database.MigrateAsync();
    await SeedData.EnsureSeededAsync(db);
    await scope.ServiceProvider.GetRequiredService<AdminSeeder>().EnsureAdminAsync();
}

app.UseExceptionHandler();
app.UseCors();
app.UseAuthentication(); // who are you? (reads the Bearer token)
app.UseAuthorization();  // may you do this? ([Authorize] attributes)
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();

/// <summary>Exposed so the integration tests can start the app.</summary>
public partial class Program;
