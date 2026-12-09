using Storefront.Api.Payments;

namespace Storefront.Api.Tests;

/// <summary>The fake gateway on its own: no HTTP, no database.</summary>
public class PaymentGatewayTests
{
    [Fact]
    public async Task A_charge_made_before_a_restart_can_still_be_refunded()
    {
        // two instances = the API before and after a restart: the second never saw the charge
        var before = new FakePaymentGateway(TimeProvider.System);
        var charge = await before.ChargeAsync(
            new ChargeRequest(10m, "USD", new PaymentCard(FakePaymentGateway.ApprovedCard, 12, DateTime.UtcNow.Year + 1, "123"), "key", "test"), default);
        var after = new FakePaymentGateway(TimeProvider.System);

        var refund = await after.RefundAsync(charge.PaymentId!, default);

        Assert.StartsWith("fake_re_", refund);
        Assert.Equal(refund, await after.RefundAsync(charge.PaymentId!, default)); // refunding twice: the same refund
    }

    [Fact]
    public async Task A_payment_id_the_fake_never_made_is_an_error() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => new FakePaymentGateway(TimeProvider.System).RefundAsync("ch_from_stripe", default));
}
