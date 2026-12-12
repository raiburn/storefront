using System.ComponentModel.DataAnnotations;

namespace Storefront.Api.Jobs;

/// <summary>
/// The "Jobs" configuration section. Checked at startup with data annotations ([Range]) instead of a hand-written
/// validator: enough when each value only needs a range.
/// </summary>
public class JobsOptions
{
    public const string Section = "Jobs";

    /// <summary>Tests turn the timer off and call MaintenanceService directly.</summary>
    public bool Enabled { get; set; } = true;

    [Range(1, 1440)]
    public int IntervalMinutes { get; set; } = 15;

    /// <summary>The first run waits this long, so it doesn't compete with startup (migrations, the first requests).</summary>
    [Range(0, 600)]
    public int StartupDelaySeconds { get; set; } = 10;

    /// <summary>The guest-cart cookie lives 30 days; a cart nobody touched for longer can't be reached any more.</summary>
    [Range(1, 365)]
    public int GuestCartDays { get; set; } = 30;

    /// <summary>How long an unmatched payment waits for its order before it's refunded.</summary>
    [Range(1, 1440)]
    public int UnmatchedPaymentMinutes { get; set; } = 15;
}
