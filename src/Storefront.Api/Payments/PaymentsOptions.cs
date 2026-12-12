using Microsoft.Extensions.Options;

namespace Storefront.Api.Payments;

public enum PaymentProvider { Fake, Stripe }

/// <summary>The "Payments" configuration section. Fake needs nothing; Stripe needs both keys (user-secrets locally).</summary>
public class PaymentsOptions
{
    public const string Section = "Payments";

    public PaymentProvider Provider { get; set; } = PaymentProvider.Fake;
    public StripeSettings Stripe { get; set; } = new();
}

public class StripeSettings
{
    /// <summary><c>sk_test_…</c> or <c>sk_live_…</c>. Server only: never sent to the browser.</summary>
    public string? SecretKey { get; set; }
    /// <summary><c>pk_test_…</c> or <c>pk_live_…</c>. Safe to send: it can only create payment methods.</summary>
    public string? PublishableKey { get; set; }
    /// <summary>Tests point this at stripe-mock. Empty means Stripe's real API.</summary>
    public string? ApiBase { get; set; }
    public int TimeoutSeconds { get; set; } = 20;
    /// <summary>
    /// <c>whsec_…</c>: the secret Stripe signs webhook events with (one per endpoint; <c>stripe listen</c> prints one
    /// for local work). Empty turns POST /api/stripe/webhook off.
    /// </summary>
    public string? WebhookSecret { get; set; }

    public bool WebhooksEnabled => !string.IsNullOrEmpty(WebhookSecret);

    public bool IsTestMode => SecretKey?.StartsWith("sk_test_", StringComparison.Ordinal) == true;
}

/// <summary>
/// Checked when the app starts (ValidateOnStart), so a missing key stops the API at boot with this message
/// instead of failing at the first shopper's checkout.
/// </summary>
public class PaymentsOptionsValidator : IValidateOptions<PaymentsOptions>
{
    public ValidateOptionsResult Validate(string? name, PaymentsOptions options)
    {
        var s = options.Stripe;
        var failures = new List<string>();
        // checked for every provider: tests receive signed webhooks while orders go through the fake gateway
        if (s.WebhooksEnabled && !s.WebhookSecret!.StartsWith("whsec_", StringComparison.Ordinal))
            failures.Add("Payments:Stripe:WebhookSecret must be a Stripe webhook signing secret (whsec_…).");
        if (options.Provider != PaymentProvider.Stripe)
            return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);

        if (s.SecretKey is not { } secret || !(secret.StartsWith("sk_test_", StringComparison.Ordinal) || secret.StartsWith("sk_live_", StringComparison.Ordinal)))
            failures.Add("Payments:Stripe:SecretKey must be a Stripe secret key (sk_test_… or sk_live_…). Set it with dotnet user-secrets.");
        if (s.PublishableKey is not { } publishable || !(publishable.StartsWith("pk_test_", StringComparison.Ordinal) || publishable.StartsWith("pk_live_", StringComparison.Ordinal)))
            failures.Add("Payments:Stripe:PublishableKey must be a Stripe publishable key (pk_test_… or pk_live_…).");
        else if (failures.Count == 0 && s.IsTestMode != publishable.StartsWith("pk_test_", StringComparison.Ordinal))
            failures.Add("The Stripe keys are from different modes: use both test keys or both live keys.");
        if (s.ApiBase is { Length: > 0 } apiBase && !Uri.TryCreate(apiBase, UriKind.Absolute, out _))
            failures.Add("Payments:Stripe:ApiBase must be an absolute URL.");
        if (s.TimeoutSeconds is < 1 or > 120)
            failures.Add("Payments:Stripe:TimeoutSeconds must be between 1 and 120.");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
