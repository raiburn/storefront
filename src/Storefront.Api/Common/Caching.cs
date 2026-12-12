using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Options;

namespace Storefront.Api.Common;

/// <summary>The "Caching" configuration section.</summary>
public class CachingOptions
{
    public const string Section = "Caching";

    /// <summary>How long a catalog response is served from memory. 0 turns catalog caching off (the tests' default).</summary>
    [Range(0, 3600)]
    public int CatalogSeconds { get; set; } = 60;
}

/// <summary>
/// The catalog's output-cache policy. ASP.NET Core's default policy refuses to cache any request with an Authorization
/// header, because most authenticated responses are personal. The catalog isn't: a signed-in shopper sees exactly what
/// a guest sees, so this policy caches regardless of who asks. Use it only on endpoints where that's true.
/// Policies are created while the app is being configured, before DI exists, so the options are read per request.
/// </summary>
public sealed class CatalogCachePolicy : IOutputCachePolicy
{
    public const string Name = "catalog";
    /// <summary>Every cached catalog response carries this tag, so one call evicts them all.</summary>
    public const string Tag = "catalog";

    ValueTask IOutputCachePolicy.CacheRequestAsync(OutputCacheContext context, CancellationToken ct)
    {
        var seconds = context.HttpContext.RequestServices.GetRequiredService<IOptions<CachingOptions>>().Value.CatalogSeconds;
        var method = context.HttpContext.Request.Method;
        var cacheable = seconds > 0 && (HttpMethods.IsGet(method) || HttpMethods.IsHead(method));

        context.EnableOutputCaching = cacheable;
        context.AllowCacheLookup = cacheable;
        context.AllowCacheStorage = cacheable;
        // many requests for the same key at once: one runs, the others wait for its response instead of all hitting SQL
        context.AllowLocking = true;
        // ?search=jacket and ?search=boots are different responses, so every query value is part of the key
        context.CacheVaryByRules.QueryKeys = "*";
        context.ResponseExpirationTimeSpan = TimeSpan.FromSeconds(Math.Max(seconds, 1));
        context.Tags.Add(Tag);
        return ValueTask.CompletedTask;
    }

    ValueTask IOutputCachePolicy.ServeFromCacheAsync(OutputCacheContext context, CancellationToken ct) => ValueTask.CompletedTask;

    /// <summary>Only a plain 200 is kept: a 404 would hide a product added a second later, and a cookie would be someone's.</summary>
    ValueTask IOutputCachePolicy.ServeResponseAsync(OutputCacheContext context, CancellationToken ct)
    {
        var response = context.HttpContext.Response;
        if (response.StatusCode != StatusCodes.Status200OK || response.Headers.SetCookie.Count > 0)
            context.AllowCacheStorage = false;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// On the admin catalog controllers: after a write succeeds (a 2xx to anything but GET), every cached catalog
/// response is evicted, so an edit shows in the shop at once instead of up to 60 seconds later. A failed write
/// throws before this runs and leaves the cache alone.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class EvictsCatalogCacheAttribute : Attribute, IAsyncResultFilter
{
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        await next();
        var http = context.HttpContext;
        if (HttpMethods.IsGet(http.Request.Method) || http.Response.StatusCode is < 200 or >= 300) return;
        await http.RequestServices.GetRequiredService<IOutputCacheStore>().EvictByTagAsync(CatalogCachePolicy.Tag, http.RequestAborted);
    }
}
