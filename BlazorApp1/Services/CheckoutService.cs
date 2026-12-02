using BlazorApp1.Data;
using Microsoft.EntityFrameworkCore;

namespace BlazorApp1.Services;

public record CheckoutOutcome(int StatusCode, string? Redirect = null, string? Message = null)
{
    public bool RestartCheckout { get; init; }
}

// Keeps duplicate callbacks in one process orderly. SQLite claims and PayPal
// request IDs provide the durable protection; this semaphore is not the lock of record.
public sealed class CheckoutGate
{
    public SemaphoreSlim Semaphore { get; } = new(1, 1);
}

public sealed class CheckoutService(AppDbContext db, PayPalClient paypal, BeatFileStore files,
    CheckoutGate gate, ILogger<CheckoutService> logger)
{
    public async Task<CheckoutOutcome> ProcessAsync(string paypalOrderId, bool allowCapture)
    {
        if (string.IsNullOrWhiteSpace(paypalOrderId) || paypalOrderId.Length > 128)
            return new(400, Message: "Invalid payment reference.");

        await gate.Semaphore.WaitAsync();
        try
        {
            var order = await db.Orders.Include(o => o.Beat)
                .FirstOrDefaultAsync(o => o.PayPalOrderId == paypalOrderId);
            if (order is null) return new(404, Message: "Order not found.");
            if (order.Status == OrderStatus.Paid)
            {
                await db.CheckoutClaims.Where(c => c.BeatId == order.BeatId && c.OrderId == order.Id).ExecuteDeleteAsync();
                return Paid(order);
            }
            if (order.Status != OrderStatus.Pending)
                return new(409, Message: "This payment needs producer support before it can be retried.");

            if (allowCapture)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT OR IGNORE INTO "CheckoutClaims" ("BeatId", "OrderId", "CreatedUtc")
                    SELECT {order.BeatId}, {order.Id}, {DateTime.UtcNow}
                    FROM "Orders" WHERE "Id" = {order.Id} AND "Status" = 'Pending';
                    """);
            }

            var claim = await db.CheckoutClaims.AsNoTracking().FirstOrDefaultAsync(c => c.BeatId == order.BeatId);
            await db.Entry(order).ReloadAsync();
            if (order.Status == OrderStatus.Paid)
            {
                await db.CheckoutClaims.Where(c => c.BeatId == order.BeatId && c.OrderId == order.Id).ExecuteDeleteAsync();
                return Paid(order);
            }
            if (claim is null || claim.OrderId != order.Id)
                return new(409, Message: allowCapture
                    ? "Another payment for this beat is being checked. Please try again shortly."
                    : "Payment has not been completed. Return to the beat page to finish checkout.");
            if (order.Beat is not null) await db.Entry(order.Beat).ReloadAsync();

            var captureAttempted = false;
            try
            {
                // Always query first: the previous request may have charged the
                // buyer even when its HTTP response or local database save failed.
                var details = await paypal.GetOrderAsync(order.PayPalOrderId);
                if (details.Capture is { Completed: true } captured)
                    return await CompleteAsync(order, captured);

                if (details.Status == "COMPLETED" || details.Capture is not null)
                    return Pending("PayPal has not confirmed a completed payment. Keep this page and check again; contact the producer if it persists.");

                if (!allowCapture)
                {
                    // Never release a claim after an uncertain capture. A delayed
                    // remote completion could otherwise sell an exclusive twice.
                    if (claim.CaptureStartedUtc is null) await ReleaseUnstartedAsync(order);
                    return Pending();
                }

                if (details.Status != "APPROVED")
                {
                    if (claim.CaptureStartedUtc is null) await ReleaseUnstartedAsync(order);
                    return new(409, Message: "Approve the payment in PayPal before finishing checkout.");
                }

                if (order.Beat is null || !order.Beat.IsAvailable)
                {
                    if (claim.CaptureStartedUtc is null) await ReleaseUnstartedAsync(order);
                    return new(409, Message: "This beat is no longer available. No new payment was requested.");
                }

                if (files.ReadinessError(order.Beat, order.IsExclusive) is { } missing)
                {
                    if (claim.CaptureStartedUtc is null) await ReleaseUnstartedAsync(order);
                    return new(409, Message: missing + " No new payment was requested.");
                }

                // Persist intent BEFORE the remote call. A crash from this point
                // onward must be treated as an uncertain charge, not an unpaid cart.
                var owned = await db.CheckoutClaims.Where(c => c.BeatId == order.BeatId && c.OrderId == order.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.CaptureStartedUtc, DateTime.UtcNow));
                if (owned != 1) return new(409, Message: "Please try checking your payment again.");

                captureAttempted = true;
                var capture = await paypal.CaptureOrderAsync(order.PayPalOrderId);
                return capture.Completed ? await CompleteAsync(order, capture) : Pending();
            }
            catch (PayPalException ex)
            {
                logger.LogWarning("Payment provider check failed for local order {OrderId}: {Issue}", order.Id, ex.Issue);
                if (captureAttempted && ex.StatusCode == System.Net.HttpStatusCode.UnprocessableEntity
                    && ex.Issue is "INSTRUMENT_DECLINED" or "ORDER_NOT_APPROVED")
                {
                    try
                    {
                        var confirmed = await paypal.GetOrderAsync(order.PayPalOrderId);
                        if (confirmed.Capture is { Completed: true } completed) return await CompleteAsync(order, completed);
                        if (confirmed.Capture is null && confirmed.Status != "COMPLETED")
                        {
                            await db.CheckoutClaims.Where(c => c.BeatId == order.BeatId && c.OrderId == order.Id).ExecuteDeleteAsync();
                            return new(422, Message: "PayPal did not complete this payment. Please approve it or choose another payment method.")
                                { RestartCheckout = true };
                        }
                    }
                    catch (PayPalException) { /* No confirmed outcome: keep the claim. */ }
                }
                // Preserve all uncertain claims. The buyer can safely retry the
                // same order and the background worker only queries its status.
                return Pending("We could not confirm your payment yet. Do not start a second purchase; use Check payment again.");
            }
        }
        finally
        {
            gate.Semaphore.Release();
        }
    }

    private async Task<CheckoutOutcome> CompleteAsync(Order order, PayPalCapture capture)
    {
        if (capture.Amount != order.Amount || !string.Equals(capture.Currency, order.Currency, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(capture.CaptureId))
        {
            logger.LogError("Payment amount or currency mismatch for local order {OrderId}; producer review required.", order.Id);
            return Pending("Your payment needs producer review. Keep your PayPal receipt and contact the producer.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        // A second instance may already have committed this same capture.
        await db.Entry(order).ReloadAsync();
        if (order.Status == OrderStatus.Paid)
        {
            await db.CheckoutClaims.Where(c => c.BeatId == order.BeatId && c.OrderId == order.Id).ExecuteDeleteAsync();
            await transaction.CommitAsync();
            return Paid(order);
        }
        if (order.Status != OrderStatus.Pending) return new(409, Message: "This order needs producer review.");

        var claim = await db.CheckoutClaims.AsNoTracking().FirstOrDefaultAsync(c => c.BeatId == order.BeatId);
        if (claim?.OrderId != order.Id)
            return Pending("Your payment needs producer review. Keep your PayPal receipt and contact the producer.");

        if (order.IsExclusive)
        {
            var updated = await db.Beats.Where(b => b.Id == order.BeatId && !b.IsSoldExclusive)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.IsSoldExclusive, true));
            if (updated != 1)
                return Pending("Your exclusive payment needs producer review. Keep your PayPal receipt and contact the producer.");
        }

        order.Status = OrderStatus.Paid;
        order.PaidUtc = DateTime.UtcNow;
        order.PayPalCaptureId = capture.CaptureId;
        order.BuyerEmail = capture.PayerEmail;
        order.BuyerName = capture.PayerName;
        await db.SaveChangesAsync();
        await db.CheckoutClaims.Where(c => c.BeatId == order.BeatId && c.OrderId == order.Id).ExecuteDeleteAsync();
        await transaction.CommitAsync();
        return Paid(order);
    }

    private Task<int> ReleaseUnstartedAsync(Order order) =>
        db.CheckoutClaims.Where(c => c.BeatId == order.BeatId && c.OrderId == order.Id && c.CaptureStartedUtc == null).ExecuteDeleteAsync();

    private static CheckoutOutcome Paid(Order order) => new(200, $"/order/{order.DownloadToken}");
    private static CheckoutOutcome Pending(string? message = null) => new(202, Message: message ??
        "Your payment is still being checked. Do not start another purchase; use Check payment again.");
}
