using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.JsonWebTokens;
using Storefront.Api.Accounts;
using Storefront.Api.Catalog;

namespace Storefront.Api.Tests;

[Collection("api")]
public class AccountsTests(ApiFactory api)
{
    private readonly HttpClient _client = api.Client();

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    private record Session(AuthResponse Auth, string RefreshCookie);

    private static string RefreshCookieFrom(HttpResponseMessage res)
    {
        var header = res.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith("sf_refresh="));
        return header.Split(';')[0]; // "sf_refresh=<value>"
    }

    private async Task<Session> Register(string? email = null, string password = "correct-horse", string name = "Ana")
    {
        var res = await _client.PostAsJsonAsync("/api/auth/register", new { email = email ?? NewEmail(), password, displayName = name });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return new Session((await res.Content.ReadFromJsonAsync<AuthResponse>())!, RefreshCookieFrom(res));
    }

    private Task<HttpResponseMessage> Login(string email, string password) =>
        _client.PostAsJsonAsync("/api/auth/login", new { email, password });

    private async Task<Session> LoginOk(string email, string password)
    {
        var res = await Login(email, password);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return new Session((await res.Content.ReadFromJsonAsync<AuthResponse>())!, RefreshCookieFrom(res));
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string url, string? token = null, string? cookie = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (cookie is not null) req.Headers.Add("Cookie", cookie);
        return _client.SendAsync(req);
    }

    [Fact]
    public async Task Register_signs_in_as_a_customer()
    {
        var email = NewEmail();
        var s = await Register(email, name: "Ana López");

        Assert.Equal(email, s.Auth.User.Email);
        Assert.Equal("Ana López", s.Auth.User.DisplayName);
        Assert.Equal(["Customer"], s.Auth.User.Roles);
        Assert.InRange(s.Auth.ExpiresAt, DateTime.UtcNow.AddMinutes(14), DateTime.UtcNow.AddMinutes(16));

        var me = await Send(HttpMethod.Get, "/api/auth/me", s.Auth.AccessToken);
        Assert.Equal(email, (await me.Content.ReadFromJsonAsync<UserDto>())!.Email);
    }

    [Fact]
    public async Task Access_token_is_a_jwt_with_id_and_roles()
    {
        var s = await Register();
        var jwt = new JsonWebToken(s.Auth.AccessToken);
        Assert.Equal(s.Auth.User.Id, jwt.Subject);
        Assert.Equal("Customer", jwt.GetClaim("role").Value);
        Assert.Equal("HS256", jwt.Alg);
    }

    [Fact]
    public async Task Refresh_cookie_is_locked_down()
    {
        var res = await _client.PostAsJsonAsync("/api/auth/register", new { email = NewEmail(), password = "correct-horse", displayName = "Ana" });
        var cookie = res.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith("sf_refresh=")).ToLowerInvariant();
        Assert.Contains("httponly", cookie);
        Assert.Contains("secure", cookie);
        Assert.Contains("samesite=strict", cookie);
        Assert.Contains("path=/api/auth", cookie);
        Assert.DoesNotContain("sf_refresh", await res.Content.ReadAsStringAsync()); // never in the body
    }

    [Fact]
    public async Task Email_must_be_unique_ignoring_case()
    {
        var email = NewEmail();
        await Register(email);
        var res = await _client.PostAsJsonAsync("/api/auth/register", new { email = email.ToUpperInvariant(), password = "another-pass", displayName = "B" });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }

    [Theory]
    [InlineData("not-an-email", "correct-horse", "Ana")]
    [InlineData("ok@example.com", "short", "Ana")]
    [InlineData("ok@example.com", "correct-horse", "")]
    public async Task Register_rejects_bad_input(string email, string password, string name)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/register", new { email, password, displayName = name });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Password_only_needs_length()
    {
        await Register(password: "alllowercase"); // no digit, upper or symbol: still fine
    }

    [Fact]
    public async Task Wrong_password_and_unknown_email_get_the_same_answer()
    {
        var email = NewEmail();
        await Register(email);

        var wrongPassword = await Login(email, "nope-nope-nope");
        var unknownEmail = await Login(NewEmail(), "nope-nope-nope");

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownEmail.StatusCode);
        Assert.Equal(
            (await wrongPassword.Content.ReadFromJsonAsync<ProblemDetails>())!.Title,
            (await unknownEmail.Content.ReadFromJsonAsync<ProblemDetails>())!.Title);
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account()
    {
        var email = NewEmail();
        await Register(email);
        for (var i = 0; i < 5; i++) await Login(email, "wrong-password");

        var res = await Login(email, "correct-horse");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal(AccountService.BadCredentials, (await res.Content.ReadFromJsonAsync<ProblemDetails>())!.Title);
    }

    [Fact]
    public async Task A_good_sign_in_resets_the_failure_count()
    {
        var email = NewEmail();
        await Register(email);
        for (var i = 0; i < 4; i++) await Login(email, "wrong-password");
        await LoginOk(email, "correct-horse");
        for (var i = 0; i < 4; i++) await Login(email, "wrong-password");
        await LoginOk(email, "correct-horse"); // 8 failures in total, never 5 in a row
    }

    [Fact]
    public async Task Protected_endpoints_need_a_valid_token()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(HttpMethod.Get, "/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(HttpMethod.Get, "/api/auth/me", "not.a.jwt")).StatusCode);

        // a token signed with another key
        var s = await Register();
        var parts = s.Auth.AccessToken.Split('.');
        var forged = $"{parts[0]}.{parts[1]}.{new string('A', parts[2].Length)}";
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(HttpMethod.Get, "/api/auth/me", forged)).StatusCode);
    }

    [Fact]
    public async Task Refresh_rotates_the_token()
    {
        var s = await Register();
        var res = await Send(HttpMethod.Post, "/api/auth/refresh", cookie: s.RefreshCookie);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var next = RefreshCookieFrom(res);
        Assert.NotEqual(s.RefreshCookie, next);
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "/api/auth/me", auth.AccessToken)).StatusCode);

        // the new one works once more
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, "/api/auth/refresh", cookie: next)).StatusCode);
    }

    [Fact]
    public async Task Replaying_an_old_refresh_token_signs_out_everywhere()
    {
        var s = await Register();
        var rotated = await Send(HttpMethod.Post, "/api/auth/refresh", cookie: s.RefreshCookie);
        var current = RefreshCookieFrom(rotated);

        // someone replays the old token later: rejected, and the current one dies too
        await Task.Delay(TimeSpan.FromSeconds(ApiFactory.ReuseGraceSeconds + 0.5));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(HttpMethod.Post, "/api/auth/refresh", cookie: s.RefreshCookie)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(HttpMethod.Post, "/api/auth/refresh", cookie: current)).StatusCode);
    }

    [Fact]
    public async Task Two_tabs_refreshing_at_once_dont_sign_the_user_out()
    {
        var s = await Register();
        var first = await Send(HttpMethod.Post, "/api/auth/refresh", cookie: s.RefreshCookie);
        var current = RefreshCookieFrom(first);

        // the second tab sent the same cookie a moment later: it gets 401, but nothing is revoked
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(HttpMethod.Post, "/api/auth/refresh", cookie: s.RefreshCookie)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, "/api/auth/refresh", cookie: current)).StatusCode);
    }

    [Fact]
    public async Task Refresh_without_or_with_a_made_up_cookie_is_401()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(HttpMethod.Post, "/api/auth/refresh")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(HttpMethod.Post, "/api/auth/refresh", cookie: "sf_refresh=made-up")).StatusCode);
    }

    [Fact]
    public async Task Logout_revokes_the_refresh_token_and_clears_the_cookie()
    {
        var s = await Register();
        var res = await Send(HttpMethod.Post, "/api/auth/logout", cookie: s.RefreshCookie);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Contains(res.Headers.GetValues("Set-Cookie"), h => h.StartsWith("sf_refresh=;") && h.Contains("expires=Thu, 01 Jan 1970"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(HttpMethod.Post, "/api/auth/refresh", cookie: s.RefreshCookie)).StatusCode);
    }

    [Fact]
    public async Task Customers_cant_use_admin_endpoints()
    {
        var s = await Register();
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Get, "/api/admin/users", s.Auth.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Put, $"/api/admin/users/{s.Auth.User.Id}/roles/admin", s.Auth.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task The_first_admin_comes_from_configuration()
    {
        var admin = await LoginOk(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        Assert.Equal(["Admin", "Customer"], admin.Auth.User.Roles);
    }

    [Fact]
    public async Task Admins_list_users_and_grant_and_remove_admin()
    {
        var admin = await LoginOk(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var email = NewEmail();
        var customer = await Register(email, name: "Searchable Person");

        var list = await Send(HttpMethod.Get, $"/api/admin/users?search={email}", admin.Auth.AccessToken);
        var found = (await list.Content.ReadFromJsonAsync<PagedResult<AdminUserDto>>())!.Items.Single();
        Assert.Equal(["Customer"], found.Roles);

        var id = customer.Auth.User.Id;
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Put, $"/api/admin/users/{id}/roles/admin", admin.Auth.AccessToken)).StatusCode);
        var promoted = await LoginOk(email, "correct-horse");
        Assert.Contains("Admin", promoted.Auth.User.Roles);

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/api/admin/users/{id}/roles/admin", admin.Auth.AccessToken)).StatusCode);
        Assert.DoesNotContain("Admin", (await LoginOk(email, "correct-horse")).Auth.User.Roles);
    }

    [Fact]
    public async Task An_admin_cant_remove_their_own_admin_role()
    {
        var admin = await LoginOk(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var res = await Send(HttpMethod.Delete, $"/api/admin/users/{admin.Auth.User.Id}/roles/admin", admin.Auth.AccessToken);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }

    [Fact]
    public async Task Granting_admin_to_an_unknown_user_is_404()
    {
        var admin = await LoginOk(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var res = await Send(HttpMethod.Put, "/api/admin/users/no-such-id/roles/admin", admin.Auth.AccessToken);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }
}
