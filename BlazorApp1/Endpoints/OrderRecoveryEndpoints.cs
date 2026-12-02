using BlazorApp1.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BlazorApp1.Endpoints;

public static class OrderRecoveryEndpoints
{
    public const string RateLimitPolicy = "order-recovery";

    public static void MapOrderRecoveryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/account/recover-order", async ([FromForm] string? email, [FromForm] string? transaction,
            AppDbContext db, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            email = email?.Trim();
            transaction = transaction?.Trim();

            // Both values are required. Never reveal whether an email alone has bought anything.
            if (string.IsNullOrWhiteSpace(email) || email.Length > 254 ||
                string.IsNullOrWhiteSpace(transaction) || transaction.Length > 128)
                return Results.LocalRedirect("/recover-order?error=1");

            var candidates = await db.Orders.AsNoTracking()
                .Where(o => o.Status == OrderStatus.Paid &&
                    (o.PayPalCaptureId == transaction || o.PayPalOrderId == transaction))
                .Select(o => new { o.BuyerEmail, o.DownloadToken })
                .ToListAsync();

            var order = candidates.FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.BuyerEmail) &&
                string.Equals(o.BuyerEmail.Trim(), email, StringComparison.OrdinalIgnoreCase));

            return order is null
                ? Results.LocalRedirect("/recover-order?error=1")
                : Results.LocalRedirect($"/order/{Uri.EscapeDataString(order.DownloadToken)}");
        }).RequireRateLimiting(RateLimitPolicy)
          .WithMetadata(new RequestSizeLimitAttribute(8192));
    }
}
