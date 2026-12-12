using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Storefront.Api.Payments;
using Stripe;

namespace Storefront.Api.Controllers;

/// <summary>
/// Stripe calls this; no user does. It needs no sign-in because the Stripe-Signature header proves the sender:
/// an HMAC of the exact body, keyed with a secret only Stripe and we know. That's why the body is read as raw text
/// here instead of bound to a model: re-serializing it would change the bytes and break the signature.
/// </summary>
[ApiController]
[Route("api/stripe/webhook")]
[AllowAnonymous]
[DisableRateLimiting] // Stripe sends bursts, and a 429 would only make it retry later
public class StripeWebhookController(StripeWebhookService webhooks, IOptions<PaymentsOptions> options, ILogger<StripeWebhookController> log)
    : ControllerBase
{
    /// <summary>Stripe's default: a signature older than this is refused, so a captured request can't be replayed later.</summary>
    private const long ToleranceSeconds = 300;

    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        var settings = options.Value.Stripe;
        if (!settings.WebhooksEnabled) return NotFound();

        // a missing header never reaches Stripe.net, which reports it as a crash rather than a StripeException
        string? signature = Request.Headers["Stripe-Signature"];
        if (string.IsNullOrEmpty(signature)) return InvalidSignature("no Stripe-Signature header");

        using var reader = new StreamReader(Request.Body);
        var json = await reader.ReadToEndAsync(ct);

        Event stripeEvent;
        try
        {
            // checks the signature (in constant time) and the timestamp, then parses. The API version of the
            // endpoint may differ from Stripe.net's; the fields we read are stable across versions, so don't throw
            stripeEvent = EventUtility.ConstructEvent(json, signature, settings.WebhookSecret,
                ToleranceSeconds, throwOnApiVersionMismatch: false);
        }
        catch (StripeException e)
        {
            return InvalidSignature(e.Message);
        }

        var outcome = await webhooks.HandleAsync(stripeEvent, ct);
        log.LogInformation("Stripe event {EventId} ({EventType}): {Outcome}", stripeEvent.Id, stripeEvent.Type, outcome);
        return Ok(new { outcome });
    }

    private ObjectResult InvalidSignature(string reason)
    {
        log.LogWarning("Refused a webhook call: {Reason}", reason);
        return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid Stripe signature.");
    }
}
