using BlazorApp1.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BlazorApp1.Services;

// Polling requires no webhook credentials. It recovers completed payments after
// a dropped browser callback or a restart, and NEVER initiates a capture.
public sealed class PaymentReconciliationWorker(IServiceScopeFactory scopes,
    IOptions<PayPalOptions> options, ILogger<PaymentReconciliationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        var lastBeatId = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (options.Value.IsConfigured)
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var batch = await (from claim in db.CheckoutClaims
                        join order in db.Orders on claim.OrderId equals order.Id
                        where claim.BeatId > lastBeatId
                        orderby claim.BeatId
                        select new { claim.BeatId, order.PayPalOrderId }).Take(20).ToListAsync(stoppingToken);
                    if (batch.Count == 0) lastBeatId = 0;
                    foreach (var item in batch)
                    {
                        if (stoppingToken.IsCancellationRequested) break;
                        lastBeatId = item.BeatId;
                        try
                        {
                            using var paymentScope = scopes.CreateScope();
                            await paymentScope.ServiceProvider.GetRequiredService<CheckoutService>().ProcessAsync(item.PayPalOrderId, allowCapture: false);
                        }
                        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                        {
                            logger.LogError(ex, "Payment reconciliation will retry beat {BeatId} on its next pass.", item.BeatId);
                        }
                    }
                    if (batch.Count < 20 || !await db.CheckoutClaims.AnyAsync(c => c.BeatId > lastBeatId, stoppingToken))
                        lastBeatId = 0;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Payment reconciliation will retry on its next pass.");
                }
            }
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) break; }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
