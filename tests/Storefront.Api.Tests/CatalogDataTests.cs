using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Storefront.Api.Data;

namespace Storefront.Api.Tests;

/// <summary>What the database itself guarantees about products, variants and categories. Each test is rolled back.</summary>
[Collection("api")]
public class CatalogDataTests(ApiFactory api)
{
    private static async Task<Product> NewProduct(StoreDbContext db, string slug = "data-test-product", string sku = "DATA-TEST-1") => new()
    {
        Name = "Data test", Slug = slug, CategoryId = (await db.Categories.FirstAsync()).Id,
        Variants = [new() { Sku = sku, Name = "One size", Price = 10m }],
    };

    [Theory]
    [InlineData("jkt-cnv-m")]   // lowercase: the binary collation tells "j" from "J"
    [InlineData("JKT CNV")]     // a space
    [InlineData("JKT_CNV")]     // an underscore
    [InlineData("")]
    public async Task A_sku_is_uppercase_letters_digits_and_dashes(string sku) => await api.RolledBack(async db =>
    {
        db.Products.Add(await NewProduct(db, sku: sku));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_ProductVariants_Sku", ex.InnerException!.Message);
    });

    [Theory]
    [InlineData("Canvas-Jacket")]
    [InlineData("canvas jacket")]
    [InlineData("-canvas")]
    [InlineData("canvas-")]
    [InlineData("añil")]
    public async Task A_slug_is_lowercase_letters_digits_and_inner_dashes(string slug) => await api.RolledBack(async db =>
    {
        db.Products.Add(await NewProduct(db, slug: slug));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_Products_Slug", ex.InnerException!.Message);
    });

    [Fact]
    public async Task A_category_slug_follows_the_same_rule() => await api.RolledBack(async db =>
    {
        db.Categories.Add(new Category { Name = "Bad", Slug = "Bad Slug" });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_Categories_Slug", ex.InnerException!.Message);
    });

    [Fact]
    public async Task An_inactive_variant_is_saved_inactive() => await api.RolledBack(async db =>
    {
        // the trap: with a database default of true, EF would skip sending `false` and the row would come back active
        var product = await NewProduct(db);
        product.Variants[0].IsActive = false;
        db.Products.Add(product);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        Assert.False(await db.ProductVariants.Where(v => v.Sku == "DATA-TEST-1").Select(v => v.IsActive).SingleAsync());
    });

    [Fact]
    public async Task A_stale_product_edit_is_refused()
    {
        // two scopes = two admins who loaded the same product; not rolled back, so it cleans up after itself
        using var setup = api.Services.CreateScope();
        var db = setup.ServiceProvider.GetRequiredService<StoreDbContext>();
        var product = await NewProduct(db, slug: $"stale-{Guid.NewGuid():N}", sku: $"STALE-{Guid.NewGuid():N}"[..20].ToUpperInvariant());
        product.IsActive = false;
        db.Products.Add(product);
        await db.SaveChangesAsync();

        try
        {
            using var a = api.Services.CreateScope();
            using var b = api.Services.CreateScope();
            var dbA = a.ServiceProvider.GetRequiredService<StoreDbContext>();
            var dbB = b.ServiceProvider.GetRequiredService<StoreDbContext>();
            var first = await dbA.Products.SingleAsync(p => p.Id == product.Id);
            var second = await dbB.Products.SingleAsync(p => p.Id == product.Id);

            first.Name = "Saved first";
            await dbA.SaveChangesAsync();
            second.Name = "Saved second, from an old copy";

            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => dbB.SaveChangesAsync());
        }
        finally
        {
            await db.ProductVariants.Where(v => v.ProductId == product.Id).ExecuteDeleteAsync();
            await db.Products.Where(p => p.Id == product.Id).ExecuteDeleteAsync();
        }
    }
}
