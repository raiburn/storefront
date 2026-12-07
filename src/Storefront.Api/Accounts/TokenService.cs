using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Storefront.Api.Data;

namespace Storefront.Api.Accounts;

/// <summary>Creates access tokens (JWT) and creates, rotates and revokes refresh tokens.</summary>
public class TokenService(StoreDbContext db, IOptions<JwtOptions> options, TimeProvider clock)
{
    private readonly JwtOptions _jwt = options.Value;

    public static SymmetricSecurityKey KeyFrom(JwtOptions jwt) => new(Encoding.UTF8.GetBytes(jwt.SigningKey));

    public (string Token, DateTime ExpiresAt) CreateAccessToken(AppUser user, IEnumerable<string> roles)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(_jwt.AccessTokenMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id),
            new(JwtRegisteredClaimNames.Email, user.Email!),
            new(JwtRegisteredClaimNames.Name, user.DisplayName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
        };
        claims.AddRange(roles.Select(r => new Claim("role", r)));

        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = _jwt.Issuer,
            Audience = _jwt.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            SigningCredentials = new SigningCredentials(KeyFrom(_jwt), SecurityAlgorithms.HmacSha256),
        });
        return (token, expires);
    }

    /// <summary>Saves a new refresh token for the user; returns the raw value for the cookie.</summary>
    public async Task<(string Raw, RefreshToken Row)> IssueRefreshTokenAsync(string userId, CancellationToken ct)
    {
        var raw = NewRawToken();
        var now = clock.GetUtcNow().UtcDateTime;
        var row = new RefreshToken
        {
            UserId = userId,
            TokenHash = Hash(raw),
            CreatedAt = now,
            ExpiresAt = now.AddDays(_jwt.RefreshTokenDays),
        };
        db.RefreshTokens.Add(row);
        await db.SaveChangesAsync(ct);
        return (raw, row);
    }

    public enum RotateResult { Rotated, Invalid, ReuseDetected }

    public record RotateOutcome(RotateResult Result, string? UserId = null, string? NewRaw = null);

    /// <summary>
    /// Swaps a refresh token for a new one. A token that was already rotated means someone is replaying
    /// an old (maybe stolen) token: every refresh token of that user is revoked.
    /// </summary>
    public async Task<RotateOutcome> RotateAsync(string raw, CancellationToken ct)
    {
        var hash = Hash(raw);
        var now = clock.GetUtcNow().UtcDateTime;

        // retry-on-failure is on, so a manual transaction must run inside the execution strategy
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var current = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash, ct);

            if (current is null)
                return new RotateOutcome(RotateResult.Invalid);

            if (current.RevokedAt is not null && current.ReplacedById is not null)
            {
                // rotated a moment ago: a race between tabs, not a replay. Reject without revoking anything;
                // the browser already holds the new cookie and its next refresh will work.
                if (current.RevokedAt > now.AddSeconds(-_jwt.RefreshReuseGraceSeconds))
                    return new RotateOutcome(RotateResult.Invalid);

                await RevokeAllAsync(current.UserId, now, ct);
                await tx.CommitAsync(ct);
                return new RotateOutcome(RotateResult.ReuseDetected, current.UserId);
            }

            if (!current.IsActive(now))
                return new RotateOutcome(RotateResult.Invalid);

            var newRaw = NewRawToken();
            var next = new RefreshToken
            {
                UserId = current.UserId,
                TokenHash = Hash(newRaw),
                CreatedAt = now,
                ExpiresAt = now.AddDays(_jwt.RefreshTokenDays),
            };
            db.RefreshTokens.Add(next);
            await db.SaveChangesAsync(ct);

            current.RevokedAt = now;
            current.ReplacedById = next.Id;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new RotateOutcome(RotateResult.Rotated, current.UserId, newRaw);
        });
    }

    public async Task RevokeAsync(string raw, CancellationToken ct)
    {
        var hash = Hash(raw);
        var now = clock.GetUtcNow().UtcDateTime;
        await db.RefreshTokens
            .Where(t => t.TokenHash == hash && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    private Task<int> RevokeAllAsync(string userId, DateTime now, CancellationToken ct) =>
        db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);

    // 32 random bytes from the OS's secure generator, URL-safe base64 (43 characters)
    private static string NewRawToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
}
