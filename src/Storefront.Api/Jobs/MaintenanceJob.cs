using Microsoft.Extensions.Options;

namespace Storefront.Api.Jobs;

/// <summary>
/// The timer. The host starts it with the app and cancels <c>stoppingToken</c> on shutdown. It's a singleton, so it
/// can't take the scoped MaintenanceService (or its DbContext) in its constructor: it creates a scope per run,
/// the way ASP.NET Core creates one per request.
/// </summary>
public class MaintenanceJob(IServiceScopeFactory scopes, IOptions<JobsOptions> options, TimeProvider clock, ILogger<MaintenanceJob> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            log.LogInformation("Background jobs are off (Jobs:Enabled = false)");
            return;
        }

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(settings.StartupDelaySeconds), clock, stoppingToken);
            // PeriodicTimer ticks every interval but never overlaps: a slow run delays the next tick instead of stacking up
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(settings.IntervalMinutes), clock);
            do
            {
                await RunAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // the app is stopping: not an error
        }
    }

    /// <summary>
    /// Since .NET 6 an exception escaping ExecuteAsync stops the whole app (BackgroundServiceExceptionBehavior.StopHost).
    /// One bad run (the database waking up, Stripe down) must not take the shop offline, so it's logged here.
    /// </summary>
    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<MaintenanceService>().RunOnceAsync(ct);
            if (!result.Ran) log.LogInformation("Maintenance skipped: another copy of the API holds the lock");
            else log.LogDebug("Maintenance run: {@Result}", result);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogError(e, "Maintenance run failed; the next one runs as usual");
        }
    }
}
