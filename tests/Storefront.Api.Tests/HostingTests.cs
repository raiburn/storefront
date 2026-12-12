using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;

namespace Storefront.Api.Tests;

/// <summary>
/// How the app is hosted on Azure: one origin serving the React build and the API, and health endpoints.
/// The React build is a temporary folder here, set as the web root the same way publish puts it in wwwroot.
/// </summary>
[Collection("api")]
public class HostingTests(ApiFactory api) : IDisposable
{
    private readonly string _webRoot = Directory.CreateTempSubdirectory("storefront-wwwroot-").FullName;

    private HttpClient Site()
    {
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), "<!doctype html><title>Storefront</title><div id=root></div>");
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "assets", "index-abc123.js"), "console.log('app')");
        return api.WithWebHostBuilder(b => b.UseSetting(WebHostDefaults.WebRootKey, _webRoot)).CreateClient();
    }

    public void Dispose() => Directory.Delete(_webRoot, recursive: true);

    [Fact]
    public async Task Liveness_answers_without_touching_the_database()
    {
        var res = await api.CreateClient().GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("ok", (await res.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["status"]);
    }

    [Fact]
    public async Task Readiness_checks_the_database()
    {
        var res = await api.CreateClient().GetAsync("/api/health/ready");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("Healthy", await res.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/orders/SF-100001")]
    [InlineData("/admin/products")]
    public async Task Any_page_route_serves_the_react_app_uncached(string path)
    {
        var res = await Site().GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<div id=root>", await res.Content.ReadAsStringAsync());
        // a new deploy must reach the browser at once, so index.html is never cached
        Assert.True(res.Headers.CacheControl?.NoCache);
    }

    [Fact]
    public async Task Built_assets_are_cached_for_a_year()
    {
        var res = await Site().GetAsync("/assets/index-abc123.js");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        // Vite puts a content hash in every asset name, so a changed file is a new URL
        Assert.Equal(TimeSpan.FromDays(365), res.Headers.CacheControl?.MaxAge);
        Assert.True(res.Headers.CacheControl?.Public);
    }

    [Theory]
    [InlineData("/api/nothing-here")]
    [InlineData("/api/orders/x/y/z")]
    public async Task An_unknown_api_path_is_a_404_not_the_react_app(string path)
    {
        var res = await Site().GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.NotEqual("text/html", res.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_missing_asset_is_a_404_not_the_react_app()
    {
        var res = await Site().GetAsync("/assets/gone-123.js");

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }
}
