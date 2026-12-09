using Storefront.Api.Payments;

namespace Storefront.Api.Tests;

/// <summary>The fake gateway on its own: no HTTP, no database.</summary>
public class PaymentGatewayTests
{
    private static ChargeRequest Request(PaymentSource source, string key = "key", string customer = "ana", decimal amount = 10m) =>
        new(amount, "USD", source, key, "test", customer);

    [Fact]
    public async Task A_charge_made_before_a_restart_can_still_be_refunded()
    {
        // two instances = the API before and after a restart: the second never saw the charge
        var before = new FakePaymentGateway();
        var charge = Assert.IsType<ChargeResult.Approved>(await before.ChargeAsync(Request(new PaymentSource.Method(FakePaymentGateway.Visa)), default));
        var after = new FakePaymentGateway();

        var refund = await after.RefundAsync(charge.PaymentId, default);

        Assert.StartsWith("fake_re_", refund);
        Assert.Equal(refund, await after.RefundAsync(charge.PaymentId, default)); // refunding twice: the same refund
    }

    [Fact]
    public async Task A_payment_id_the_fake_never_made_is_an_error() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => new FakePaymentGateway().RefundAsync("pi_from_stripe", default));

    [Fact]
    public async Task A_3d_secure_payment_finishes_once_for_the_customer_and_amount_it_was_made_for()
    {
        var gateway = new FakePaymentGateway();
        var action = Assert.IsType<ChargeResult.NeedsAction>(
            await gateway.ChargeAsync(Request(new PaymentSource.Method(FakePaymentGateway.AuthenticationRequired), "k1"), default));
        Assert.Empty(gateway.Charges); // nothing charged while the bank waits
        var intent = new PaymentSource.Intent(action.PaymentIntentId);

        Assert.IsType<ChargeResult.Declined>(await gateway.ChargeAsync(Request(intent, "k2", customer: "bob"), default));
        Assert.IsType<ChargeResult.Declined>(await gateway.ChargeAsync(Request(intent, "k3", amount: 11m), default));
        Assert.IsType<ChargeResult.Approved>(await gateway.ChargeAsync(Request(intent, "k4"), default));
        Assert.IsType<ChargeResult.Declined>(await gateway.ChargeAsync(Request(intent, "k5"), default)); // used up
        Assert.Single(gateway.Charges);
    }
}
