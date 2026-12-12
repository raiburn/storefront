using System.Net;
using Microsoft.Extensions.Options;
using Stripe;

namespace Storefront.Api.Payments;

/// <summary>
/// Charges through Stripe with the official SDK. The flow is "confirm on the server": the browser only turns the
/// card into a payment method (<c>pm_…</c>); this class creates the PaymentIntent and confirms it in one call,
/// inside the order's transaction. If the bank wants 3-D Secure, the intent waits (<c>requires_action</c>); after the
/// shopper passes the challenge, the page places the order again and <see cref="ConfirmAsync"/> finishes it.
/// </summary>
public class StripePaymentGateway : IPaymentGateway
{
    public const string CustomerKey = "customer";

    private readonly StripeClient _stripe;
    private readonly StripeSettings _settings;

    /// <summary>The HttpClient comes from IHttpClientFactory (AddHttpClient in Program.cs), which pools connections.</summary>
    public StripePaymentGateway(HttpClient http, IOptions<PaymentsOptions> options)
    {
        _settings = options.Value.Stripe;
        var clientOptions = new StripeClientOptions
        {
            ApiKey = _settings.SecretKey,
            // retries are safe because every call below carries an idempotency key
            HttpClient = new SystemNetHttpClient(http, maxNetworkRetries: 2, enableTelemetry: false),
        };
        if (!string.IsNullOrEmpty(_settings.ApiBase)) clientOptions.ApiBase = _settings.ApiBase;
        _stripe = new StripeClient(clientOptions);
    }

    public async Task<ChargeResult> ChargeAsync(ChargeRequest request, CancellationToken ct)
    {
        try
        {
            return request.Source switch
            {
                PaymentSource.Method m => FromIntent(await Call(() => _stripe.V1.PaymentIntents.CreateAsync(new PaymentIntentCreateOptions
                {
                    Amount = ToMinorUnits(request.Amount),
                    Currency = request.Currency.ToLowerInvariant(),
                    PaymentMethod = m.Id,
                    Confirm = true,
                    // "manual": after 3-D Secure the intent waits for our server to confirm it, inside the order's transaction
                    ConfirmationMethod = "manual",
                    UseStripeSdk = true, // the next action, if any, is one Stripe.js can show in our page
                    // Cards only, named outright: Stripe refuses AutomaticPaymentMethods next to ConfirmationMethod "manual",
                    // and without either it takes every method in the Dashboard, some of which redirect (and need a return_url).
                    AllowedPaymentMethodTypes = ["card"],
                    Description = request.Description,
                    Metadata = new() { [CustomerKey] = request.CustomerId },
                }, Options(request.IdempotencyKey), ct), ct)),
                PaymentSource.Intent i => await ConfirmAsync(i.Id, request, ct),
                _ => throw new ArgumentOutOfRangeException(nameof(request)),
            };
        }
        catch (StripeException e) when (e.StripeError?.Type == "card_error")
        {
            // declined, wrong CVC, expired…: Stripe's message is written for the shopper
            return new ChargeResult.Declined(e.StripeError.Message ?? "Your card was declined.");
        }
        catch (StripeException e) when (e.StripeError?.Code == "resource_missing")
        {
            return new ChargeResult.Declined("This card can't be used. Enter it again.");
        }
    }

    /// <summary>
    /// Second half of 3-D Secure. Checks the intent is this customer's, for this amount, and waiting for us, then
    /// confirms it. A shopper can't finish someone else's payment, or pay a changed cart with an old intent.
    /// </summary>
    private async Task<ChargeResult> ConfirmAsync(string intentId, ChargeRequest request, CancellationToken ct)
    {
        var intent = await Call(() => _stripe.V1.PaymentIntents.GetAsync(intentId, null, null, ct), ct);
        var ours = intent.Metadata.GetValueOrDefault(CustomerKey) == request.CustomerId
                   && intent.Amount == ToMinorUnits(request.Amount)
                   && string.Equals(intent.Currency, request.Currency, StringComparison.OrdinalIgnoreCase);
        if (!ours || intent.Status != "requires_confirmation")
            return new ChargeResult.Declined("This payment doesn't match your order any more. Enter your card again.");

        return FromIntent(await Call(() => _stripe.V1.PaymentIntents.ConfirmAsync(intentId, new PaymentIntentConfirmOptions { UseStripeSdk = true },
            Options(request.IdempotencyKey), ct), ct));
    }

    public async Task<string> RefundAsync(string paymentId, CancellationToken ct)
    {
        if (!paymentId.StartsWith("pi_", StringComparison.Ordinal))
            throw new InvalidOperationException($"{paymentId} isn't a Stripe payment (was it made by the fake gateway?).");
        var refund = await Call(() => _stripe.V1.Refunds.CreateAsync(new RefundCreateOptions { PaymentIntent = paymentId },
            Options("refund:" + paymentId), ct), ct); // one refund per payment, however often this runs
        return refund.Id;
    }

    /// <summary>A payment (<c>pi_…</c>) or a dispute (<c>du_…</c>) in Stripe's dashboard, test or live from the key.</summary>
    public string? DashboardUrl(string stripeId)
    {
        var page = stripeId switch
        {
            _ when stripeId.StartsWith("pi_", StringComparison.Ordinal) => "payments",
            _ when stripeId.StartsWith("du_", StringComparison.Ordinal) => "disputes",
            _ => null,
        };
        return page is null ? null : $"https://dashboard.stripe.com/{(_settings.IsTestMode ? "test/" : "")}{page}/{stripeId}";
    }

    /// <summary>What a PaymentIntent's status means for the order.</summary>
    public static ChargeResult FromIntent(PaymentIntent intent) => intent.Status switch
    {
        "succeeded" => new ChargeResult.Approved(intent.Id),
        "requires_action" => new ChargeResult.NeedsAction(intent.Id, intent.ClientSecret),
        // anything else after a confirm means it didn't go through (requires_payment_method = declined)
        _ => new ChargeResult.Declined(intent.LastPaymentError?.Message ?? "Your card was declined."),
    };

    /// <summary>
    /// Stripe counts money in the currency's smallest unit as an integer: $45.50 is 4550. Converting a decimal is
    /// exact (no floating point), and a fraction of a cent is a bug, not something to round away.
    /// </summary>
    public static long ToMinorUnits(decimal amount)
    {
        var cents = amount * 100m;
        if (cents <= 0 || cents != decimal.Truncate(cents))
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "An amount to charge must be positive with at most 2 decimals.");
        return (long)cents;
    }

    private static RequestOptions Options(string idempotencyKey) => new() { IdempotencyKey = idempotencyKey };

    /// <summary>Stripe down, slow or rate-limiting us becomes PaymentUnavailableException (503). Other errors are bugs and stay 500s.</summary>
    private static async Task<T> Call<T>(Func<Task<T>> call, CancellationToken ct)
    {
        try
        {
            return await call();
        }
        catch (StripeException e) when (e.HttpStatusCode >= HttpStatusCode.InternalServerError || e.HttpStatusCode == HttpStatusCode.TooManyRequests
                                        || e.StripeError?.Type == "api_connection_error" || e.InnerException is HttpRequestException)
        {
            throw new PaymentUnavailableException(e);
        }
        catch (HttpRequestException e)
        {
            throw new PaymentUnavailableException(e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested) // HttpClient's timeout, not the shopper leaving
        {
            throw new PaymentUnavailableException(e);
        }
    }
}
