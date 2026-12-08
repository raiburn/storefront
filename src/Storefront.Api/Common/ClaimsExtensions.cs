using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Storefront.Api.Common;

public static class ClaimsExtensions
{
    /// <summary>
    /// The signed-in user's id (the JWT "sub" claim). An extension method: written here, called as if
    /// ClaimsPrincipal had it, so controllers write <c>User.Id()</c>.
    /// </summary>
    public static string Id(this ClaimsPrincipal user) =>
        user.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? throw new InvalidOperationException("No signed-in user.");
}
