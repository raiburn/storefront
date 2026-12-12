using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Storefront.Api.Data;
using Storefront.Api.Jobs;

namespace Storefront.Api.Tests;

/// <summary>
/// The background job's work. The factory turns the timer off (Jobs:Enabled = false), so these tests call
/// MaintenanceService the way MaintenanceJob does: a new scope per run. One test turns the timer on to see it work on its own.
/// </summary>
[Collection("api")]
public class BackgroundJobTests(ApiFactory api) : OrderTestBase(api)
{
    private static readonly DateTime Now = DateTime.UtcNow;

    // ---------------- guest carts (rule 1) ----------------

    [Fact]
    public async Task Guest_carts_untouched_for_more_than_30_days_are_deleted_with_their_items()
    {
        var old = await Cart(userId: null, updated: Now.AddDays(-31), withItem: true);
        var recent = await Cart(userId: null, updated: Now.AddDays(-29), withItem: true);

        await Run();

        Assert.False(await CartExists(old));
        Assert.Equal(0, await ItemCount(old)); // the database's cascade took the items
        Assert.True(await CartExists(recent));
    }

    [Fact]
    public async Task A_customers_cart_is_never_deleted_however_old()
    {
        var customer = await NewCustomerId();
        var cart = await Cart(userId: customer, updated: Now.AddDays(-400), withItem: true);

        await Run();

        Assert.True(await CartExists(cart));
    }

    // ---------------- unmatched payments (rules 2–5) ----------------

    [Fact]
    public async Task A_payment_with_no_order_after_15_minutes_is_refunded()
    {
        var id = await Unmatched(minutesAgo: 20);

        await Run();

        var row = await Load(id);
        Assert.NotNull(row.ResolvedAt);
        Assert.StartsWith("fake_re_", row.RefundId);
        Assert.True(Gateway.WasRefunded(id));
    }

    [Fact]
    public async Task A_payment_whose_order_turned_up_is_resolved_without_a_refund()
    {
        var sku = await Stocked(5);
        var me = await NewCustomer();
        await me.Add(sku, 1);
        var order = await me.PlaceOk((await me.Quote()).Total);
        var paymentId = await PaymentIdOf(order.Number);
        await Unmatched(minutesAgo: 20, id: paymentId);

        await Run();

        var row = await Load(paymentId);
        Assert.NotNull(row.ResolvedAt);
        Assert.Null(row.RefundId);
        Assert.False(Gateway.WasRefunded(paymentId));
    }

    [Fact]
    public async Task A_payment_younger_than_15_minutes_is_left_alone()
    {
        var id = await Unmatched(minutesAgo: 5);

        await Run();

        Assert.Null((await Load(id)).ResolvedAt);
        Assert.False(Gateway.WasRefunded(id));
    }

    [Fact]
    public async Task One_refund_failing_doesnt_stop_the_others_and_it_stays_open()
    {
        // the fake gateway refuses to refund a charge it never made, which stands in for Stripe failing
        var failing = await Unmatched(minutesAgo: 30, id: "pi_unknown_" + Guid.NewGuid().ToString("N")[..12]);
        var fine = await Unmatched(minutesAgo: 20);

        var result = await Run();

        Assert.True(result.PaymentsFailed >= 1);
        Assert.Null((await Load(failing)).ResolvedAt);
        Assert.NotNull((await Load(fine)).ResolvedAt);
    }

    [Fact]
    public async Task Refunding_again_after_a_crash_gets_the_same_refund()
    {
        var id = await Unmatched(minutesAgo: 20);
        await Run();
        var first = (await Load(id)).RefundId;

        // as if the job crashed after refunding but before saving: the row is open again
        await Db(db => db.UnmatchedPayments.Where(u => u.PaymentIntentId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ResolvedAt, (DateTime?)null).SetProperty(u => u.RefundId, (string?)null)));
        await Run();

        Assert.Equal(first, (await Load(id)).RefundId);
    }

    // ---------------- the lock (rule 9) ----------------

    [Fact]
    public async Task A_run_skips_its_turn_while_another_copy_holds_the_lock()
    {
        var old = await Cart(userId: null, updated: Now.AddDays(-40), withItem: false);

        // "another copy of the API": a separate connection holding the same application lock
        await using var other = new SqlConnection(await ConnectionString());
        await other.OpenAsync();
        await using (var take = other.CreateCommand())
        {
            take.CommandText = "EXEC sp_getapplock @Resource = @name, @LockMode = 'Exclusive', @LockOwner = 'Session'";
            take.Parameters.AddWithValue("@name", MaintenanceService.LockName);
            await take.ExecuteNonQueryAsync();
        }

        var skipped = await Run();
        Assert.False(skipped.Ran);
        Assert.True(await CartExists(old));

        await using (var release = other.CreateCommand())
        {
            release.CommandText = "EXEC sp_releaseapplock @Resource = @name, @LockOwner = 'Session'";
            release.Parameters.AddWithValue("@name", MaintenanceService.LockName);
            await release.ExecuteNonQueryAsync();
        }

        var ran = await Run();
        Assert.True(ran.Ran);
        Assert.False(await CartExists(old));
    }

    // ---------------- the timer (rules 6–7) ----------------

    [Fact]
    public async Task With_the_timer_on_the_job_runs_by_itself_after_startup()
    {
        var old = await Cart(userId: null, updated: Now.AddDays(-35), withItem: false);

        using var withJobs = Api.WithWebHostBuilder(b => b
            .UseSetting("Jobs:Enabled", "true")
            .UseSetting("Jobs:StartupDelaySeconds", "0"));
        _ = withJobs.Services; // builds and starts the host, and with it the hosted service

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (await CartExists(old) && DateTime.UtcNow < deadline) await Task.Delay(200);
        Assert.False(await CartExists(old));
    }

    // ---------------- helpers ----------------

    private async Task<MaintenanceResult> Run()
    {
        await using var scope = Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MaintenanceService>().RunOnceAsync(default);
    }

    private async Task<T> Db<T>(Func<StoreDbContext, Task<T>> body)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider.GetRequiredService<StoreDbContext>());
    }

    private Task<string> ConnectionString() => Db(db => Task.FromResult(db.Database.GetConnectionString()!));

    private async Task<Guid> Cart(string? userId, DateTime updated, bool withItem) => await Db(async db =>
    {
        var cart = new Cart { UserId = userId, CreatedAt = updated, UpdatedAt = updated };
        if (withItem)
        {
            var variant = await db.ProductVariants.Where(v => v.IsActive).Select(v => new { v.Id, v.Price }).FirstAsync();
            cart.Items.Add(new CartItem { VariantId = variant.Id, Quantity = 1, UnitPriceWhenAdded = variant.Price, AddedAt = updated });
        }
        db.Carts.Add(cart);
        await db.SaveChangesAsync();
        return cart.Id;
    });

    private Task<bool> CartExists(Guid id) => Db(db => db.Carts.AnyAsync(c => c.Id == id));
    private Task<int> ItemCount(Guid id) => Db(db => db.CartItems.CountAsync(i => i.CartId == id));

    private async Task<string> NewCustomerId()
    {
        var email = $"jobs-{Guid.NewGuid():N}@example.com";
        await _client.PostAsync("/api/auth/register", System.Net.Http.Json.JsonContent.Create(new { email, password = "correct-horse", displayName = "Jobs" }));
        return await Db(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync());
    }

    /// <summary>An open unmatched payment. The default id is one the fake gateway can refund ("fake_ch_…").</summary>
    private async Task<string> Unmatched(int minutesAgo, string? id = null)
    {
        id ??= "fake_ch_orphan" + Guid.NewGuid().ToString("N")[..12];
        await Db(async db =>
        {
            db.UnmatchedPayments.Add(new UnmatchedPayment { PaymentIntentId = id, Amount = 45.50m, Currency = "USD", CreatedAt = Now.AddMinutes(-minutesAgo) });
            return await db.SaveChangesAsync();
        });
        return id;
    }

    private Task<UnmatchedPayment> Load(string id) => Db(db => db.UnmatchedPayments.AsNoTracking().SingleAsync(u => u.PaymentIntentId == id));

    private Task<string> PaymentIdOf(string number) => Db(db => db.Orders.Where(o => o.Number == number).Select(o => o.PaymentId!).SingleAsync());
}
