using System.Security.Cryptography;
using BlazorApp1.Data;
using BlazorApp1.Services;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BlazorApp1.Endpoints;

public static class StoreEndpoints
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public record CreateOrderRequest(int BeatId, bool Exclusive);
    public record CaptureOrderRequest(string OrderId);

    public static void MapStoreEndpoints(this IEndpointRouteBuilder app)
    {
        // ---- Public media (cover art + tagged preview audio) ----
        app.MapGet("/media/cover/{id:int}", async (int id, AppDbContext db, BeatFileStore files) =>
        {
            var beat = await db.Beats.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id);
            return ServeFile(files.GetPath(id, beat?.CoverFile));
        });

        app.MapGet("/media/preview/{id:int}", async (int id, AppDbContext db, BeatFileStore files) =>
        {
            var beat = await db.Beats.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id && b.IsPublished);
            return ServeFile(files.GetPath(id, beat?.PreviewFile));
        });

        app.MapPost("/api/beats/{id:int}/play", async (int id, AppDbContext db) =>
        {
            await db.Beats.Where(b => b.Id == id).ExecuteUpdateAsync(s => s.SetProperty(b => b.PlayCount, b => b.PlayCount + 1));
            return Results.NoContent();
        }).DisableAntiforgery();

        // ---- PayPal checkout ----
        app.MapPost("/api/checkout/create", async (CreateOrderRequest req, AppDbContext db, PayPalClient paypal, BeatFileStore files,
            IOptions<PayPalOptions> ppOpt, IOptions<StoreOptions> store) =>
        {
            if (!ppOpt.Value.IsConfigured) return Results.Problem("Checkout is not configured yet.", statusCode: 503);

            var beat = await db.Beats.FirstOrDefaultAsync(b => b.Id == req.BeatId);
            if (beat is null || !beat.IsAvailable) return Results.BadRequest("This beat is no longer available.");
            if (files.ReadinessError(beat, req.Exclusive) is { } missing) return Results.Conflict(new { detail = missing });
            if (await db.CheckoutClaims.AnyAsync(c => c.BeatId == beat.Id))
                return Results.Conflict(new { detail = "Another payment for this beat is being checked. Please try again shortly." });

            var order = new Order
            {
                BeatId = beat.Id,
                Currency = store.Value.Currency,
                DownloadToken = NewToken(),
            };

            if (req.Exclusive)
            {
                if (beat.ExclusivePrice is not { } exclusive) return Results.BadRequest("Contact us for exclusive pricing on this beat.");
                Licensing.ApplyExclusive(order);
                order.Amount = exclusive;
            }
            else
            {
                Licensing.ApplyLease(order);
                order.Amount = Licensing.LeasePrice(beat, store.Value);
            }

            if (order.Amount <= 0) return Results.Problem("This beat’s price needs producer review.", statusCode: 503);
            try
            {
                order.PayPalOrderId = await paypal.CreateOrderAsync(order.Amount, order.Currency,
                    $"{beat.Title} - {order.LicenseName}", $"beat-{beat.Id}");
            }
            catch (PayPalException)
            {
                return Results.Problem("PayPal is unavailable. No payment was requested; please try again shortly.", statusCode: 503);
            }
            db.Orders.Add(order);
            await db.SaveChangesAsync();

            return Results.Ok(new { id = order.PayPalOrderId });
        }).RequireRateLimiting("checkout");

        app.MapPost("/api/checkout/capture", async (CaptureOrderRequest req, CheckoutService checkout) =>
        {
            var result = await checkout.ProcessAsync(req.OrderId, allowCapture: true);
            return Results.Json(new { redirect = result.Redirect, detail = result.Message, restartCheckout = result.RestartCheckout }, statusCode: result.StatusCode);
        }).RequireRateLimiting("checkout");

        app.MapPost("/api/checkout/check", async (CaptureOrderRequest req, CheckoutService checkout) =>
        {
            var result = await checkout.ProcessAsync(req.OrderId, allowCapture: false);
            return Results.Json(new { redirect = result.Redirect, detail = result.Message }, statusCode: result.StatusCode);
        }).RequireRateLimiting("checkout");

        app.MapPost("/admin/orders/{id:int}/check", async (int id, HttpContext http, IAntiforgery antiforgery,
            AppDbContext db, CheckoutService checkout) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest("Please reload the page and try again."); }
            var reference = await db.Orders.Where(o => o.Id == id).Select(o => o.PayPalOrderId).FirstOrDefaultAsync();
            if (reference is null) return Results.NotFound();
            var result = await checkout.ProcessAsync(reference, allowCapture: false);
            return Results.LocalRedirect($"/admin/orders?checked={result.StatusCode}");
        }).RequireAuthorization();

        // ---- Paid downloads ----
        app.MapGet("/download/{token}/{kind}", async (string token, string kind, AppDbContext db, BeatFileStore files) =>
        {
            var order = await db.Orders.Include(o => o.Beat)
                .FirstOrDefaultAsync(o => o.DownloadToken == token && o.Status == OrderStatus.Paid);
            if (order?.Beat is null) return Results.NotFound();

            var beat = order.Beat;
            var (allowed, file) = kind switch
            {
                "mp3" => (order.IncludesMp3, beat.Mp3File),
                "wav" => (order.IncludesWav, beat.WavFile),
                "stems" => (order.IncludesStems, beat.StemsFile),
                _ => (false, null)
            };
            var path = allowed ? files.GetPath(beat.Id, file) : null;
            if (path is null) return Results.NotFound();

            order.DownloadCount++;
            await db.SaveChangesAsync();

            var downloadName = $"{Slug.From(beat.Title)}-{kind}{Path.GetExtension(path)}";
            return Results.File(path, ContentType(path), downloadName, enableRangeProcessing: true);
        });
    }

    internal static IResult ServeFile(string? path)
    {
        if (path is null) return Results.NotFound();
        return Results.File(path, ContentType(path), enableRangeProcessing: true,
            lastModified: File.GetLastWriteTimeUtc(path));
    }

    private static string ContentType(string path) =>
        ContentTypes.TryGetContentType(path, out var type) ? type : "application/octet-stream";

    private static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
}
