using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using BlazorApp1.Data;
using BlazorApp1.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BlazorApp1.Endpoints;

public static class AdminEndpoints
{
    public const string LoginRateLimit = "admin-login";

    public class BeatForm
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string? Description { get; set; }
        public string? Genre { get; set; }
        public string? Mood { get; set; }
        public int? Bpm { get; set; }
        public string? Key { get; set; }
        public string? Tags { get; set; }
        public decimal? LeasePrice { get; set; }
        public decimal? ExclusivePrice { get; set; }
        public bool IsPublished { get; set; }
        public bool IsFeatured { get; set; }
        public IFormFile? Cover { get; set; }
        public IFormFile? Preview { get; set; }
        public IFormFile? Mp3 { get; set; }
        public IFormFile? Wav { get; set; }
        public IFormFile? Stems { get; set; }
    }

    public static void MapAdminEndpoints(this IEndpointRouteBuilder app, long maxUploadBytes)
    {
        app.MapPost("/account/login", async ([FromForm] string username, [FromForm] string password, [FromForm] string? returnUrl,
            HttpContext http, IOptions<AdminOptions> opt) =>
        {
            var admin = opt.Value;
            if (string.IsNullOrEmpty(admin.Password) || !FixedEquals(username, admin.Username) || !FixedEquals(password, admin.Password))
                return Results.Redirect("/admin/login?error=1");

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, admin.Username)], CookieAuthenticationDefaults.AuthenticationScheme);
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity),
                new AuthenticationProperties { IsPersistent = true });

            return Results.LocalRedirect(returnUrl is { Length: > 0 } && returnUrl.StartsWith("/admin") ? returnUrl : "/admin");
        }).RequireRateLimiting(LoginRateLimit);

        var admin = app.MapGroup("/admin").RequireAuthorization();

        app.MapPost("/account/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect("/");
        }).RequireAuthorization();

        admin.MapPost("/beats/save", async ([FromForm] BeatForm form, AppDbContext db, BeatFileStore files) =>
        {
            var isNew = form.Id == 0;
            var beat = isNew ? new Beat() : await db.Beats.FindAsync(form.Id);
            if (beat is null) return Results.NotFound();

            var back = isNew ? "/admin/beats/new" : $"/admin/beats/{form.Id}";
            if (string.IsNullOrWhiteSpace(form.Title)) return Results.Redirect($"{back}?error={Uri.EscapeDataString("Title is required.")}");
            if (isNew && form.Preview is null) return Results.Redirect($"{back}?error={Uri.EscapeDataString("A preview audio file is required for new beats.")}");

            beat.Title = form.Title.Trim();
            beat.Description = Clean(form.Description);
            beat.Genre = Clean(form.Genre);
            beat.Mood = Clean(form.Mood);
            beat.Bpm = form.Bpm is > 0 and < 400 ? form.Bpm : null;
            beat.Key = Clean(form.Key);
            beat.Tags = Clean(form.Tags);
            beat.LeasePrice = form.LeasePrice is > 0 ? Math.Round(form.LeasePrice.Value, 2) : null;
            beat.ExclusivePrice = form.ExclusivePrice is > 0 ? Math.Round(form.ExclusivePrice.Value, 2) : null;
            beat.IsPublished = form.IsPublished;
            beat.IsFeatured = form.IsFeatured;
            beat.Slug = await UniqueSlugAsync(db, beat.Title, beat.Id);

            if (isNew) db.Beats.Add(beat);
            await db.SaveChangesAsync(); // need the Id before saving files

            try
            {
                if (form.Cover is { Length: > 0 }) beat.CoverFile = await files.SaveAsync(beat.Id, BeatFileKind.Cover, form.Cover, beat.CoverFile);
                if (form.Preview is { Length: > 0 }) beat.PreviewFile = await files.SaveAsync(beat.Id, BeatFileKind.Preview, form.Preview, beat.PreviewFile);
                if (form.Mp3 is { Length: > 0 }) beat.Mp3File = await files.SaveAsync(beat.Id, BeatFileKind.Mp3, form.Mp3, beat.Mp3File);
                if (form.Wav is { Length: > 0 }) beat.WavFile = await files.SaveAsync(beat.Id, BeatFileKind.Wav, form.Wav, beat.WavFile);
                if (form.Stems is { Length: > 0 }) beat.StemsFile = await files.SaveAsync(beat.Id, BeatFileKind.Stems, form.Stems, beat.StemsFile);
            }
            catch (InvalidOperationException ex)
            {
                await db.SaveChangesAsync();
                return Results.Redirect($"/admin/beats/{beat.Id}?error={Uri.EscapeDataString(ex.Message)}");
            }

            await db.SaveChangesAsync();
            return Results.Redirect($"/admin?saved={Uri.EscapeDataString(beat.Title)}");
        }).WithMetadata(new RequestSizeLimitAttribute(maxUploadBytes))
          .WithFormOptions(multipartBodyLengthLimit: maxUploadBytes);

        admin.MapPost("/beats/{id:int}/delete", async (int id, AppDbContext db, BeatFileStore files) =>
        {
            var beat = await db.Beats.FindAsync(id);
            if (beat is null) return Results.Redirect("/admin");

            if (await db.Orders.AnyAsync(o => o.BeatId == id && o.Status == OrderStatus.Paid))
            {
                // Buyers still need their downloads — hide it instead of deleting.
                beat.IsPublished = false;
                await db.SaveChangesAsync();
                return Results.Redirect($"/admin?saved={Uri.EscapeDataString(beat.Title + " was unpublished (it has paid orders, so files are kept for buyers)")}");
            }

            await db.Orders.Where(o => o.BeatId == id).ExecuteDeleteAsync();
            db.Beats.Remove(beat);
            await db.SaveChangesAsync();
            files.DeleteAll(id);
            return Results.Redirect($"/admin?saved={Uri.EscapeDataString(beat.Title + " deleted")}");
        });

        admin.MapPost("/beats/{id:int}/toggle/{field}", async (int id, string field, AppDbContext db) =>
        {
            var beat = await db.Beats.FindAsync(id);
            if (beat is null) return Results.NotFound();
            if (field == "published") beat.IsPublished = !beat.IsPublished;
            else if (field == "featured") beat.IsFeatured = !beat.IsFeatured;
            await db.SaveChangesAsync();
            return Results.Redirect("/admin");
        });
    }

    private static async Task<string> UniqueSlugAsync(AppDbContext db, string title, int beatId)
    {
        var baseSlug = Slug.From(title);
        var slug = baseSlug;
        for (var i = 2; await db.Beats.AnyAsync(b => b.Slug == slug && b.Id != beatId); i++)
            slug = $"{baseSlug}-{i}";
        return slug;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
}
