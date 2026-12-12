using System.ComponentModel.DataAnnotations;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Storefront.Api.Common;

/// <summary>The "RateLimits" configuration section: requests allowed per minute.</summary>
public class RateLimitOptions
{
    public const string Section = "RateLimits";

    /// <summary>Sign-in, sign-up and refresh, per IP address.</summary>
    [Range(1, 100_000)]
    public int AuthPerMinute { get; set; } = 10;

    /// <summary>Placing an order, per signed-in customer.</summary>
    [Range(1, 100_000)]
    public int OrdersPerMinute { get; set; } = 5;
}

/// <summary>
/// The rate-limit policies, used as [EnableRateLimiting(RateLimits.Auth)] on the endpoints they protect. Each is a
/// fixed window of one minute, partitioned: every IP address (or customer) gets its own counter.
/// </summary>
public static class RateLimits
{
    public const string Auth = "auth";
    public const string Orders = "orders";

    public static IServiceCollection AddStorefrontRateLimits(this IServiceCollection services)
    {
        services.AddOptions<RateLimitOptions>().BindConfiguration(RateLimitOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        return services.AddRateLimiter(o =>
        {
            // per IP: password guessing across many accounts from one machine. Behind App Service the IP comes from
            // X-Forwarded-For (ForwardedHeaders is on there); the TestServer has none, so tests share "unknown"
            o.AddPolicy(Auth, http => RateLimitPartition.GetFixedWindowLimiter(
                "ip:" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => Window(Limits(http).AuthPerMinute)));

            // per customer, whatever their IP: card testing spreads over many addresses but needs one account.
            // This runs after authentication, so User is known; [Authorize] on the endpoint means it always is.
            o.AddPolicy(Orders, http => RateLimitPartition.GetFixedWindowLimiter(
                "user:" + (http.User.Identity?.IsAuthenticated == true ? http.User.Id() : http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => Window(Limits(http).OrdersPerMinute)));

            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (context, ct) =>
            {
                var http = context.HttpContext;
                var seconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                    ? (int)Math.Ceiling(retryAfter.TotalSeconds)
                    : 60;
                http.Response.Headers.RetryAfter = seconds.ToString();
                await http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = http,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = $"Too many attempts. Try again in {seconds} seconds.",
                    },
                });
            };
        });
    }

    private static RateLimitOptions Limits(HttpContext http) => http.RequestServices.GetRequiredService<IOptions<RateLimitOptions>>().Value;

    /// <summary>QueueLimit 0: over the limit is refused at once, not held until the window resets.</summary>
    private static FixedWindowRateLimiterOptions Window(int permits) => new()
    {
        PermitLimit = permits,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
    };
}
