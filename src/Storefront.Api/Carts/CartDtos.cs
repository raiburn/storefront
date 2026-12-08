using System.ComponentModel.DataAnnotations;
using Storefront.Api.Data;

namespace Storefront.Api.Carts;

/// <summary>Why a line can't be bought as it is. Null on a line without problems.</summary>
public enum CartProblem
{
    /// <summary>The product isn't sold any more.</summary>
    Unavailable,
    /// <summary>Nothing left to ship.</summary>
    OutOfStock,
    /// <summary>Some left, but fewer than the line asks for (see Available).</summary>
    NotEnoughStock,
}

public record CartLineDto(
    string Sku,
    string ProductName,
    string ProductSlug,
    string VariantName,
    string? ImageUrl,
    decimal UnitPrice,
    int Quantity,
    decimal LineTotal,
    int Available,
    CartProblem? Problem,
    /// <summary>The price when the line was added, only when it has changed since.</summary>
    decimal? PreviousPrice);

public record CartDto(IReadOnlyList<CartLineDto> Items, int ItemCount, decimal Subtotal, bool HasProblems)
{
    public static readonly CartDto Empty = new([], 0, 0m, false);
}

public record AddCartItemRequest(
    [Required] string Sku,
    [Range(1, StoreDbContext.MaxCartQuantity)] int Quantity = 1);

public record SetCartQuantityRequest([Range(0, StoreDbContext.MaxCartQuantity)] int Quantity);

/// <summary>Whose cart: a signed-in customer's (UserId) or a guest's (the id from the cookie, if any).</summary>
public record CartOwner(string? UserId, Guid? GuestCartId);

/// <summary>A cart after a change. NewGuestCartId is set when a guest cart was just created, so the cookie gets written.</summary>
public record CartResult(CartDto Cart, Guid? NewGuestCartId = null);
