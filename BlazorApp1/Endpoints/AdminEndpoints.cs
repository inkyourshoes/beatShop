using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using BlazorApp1.Data;
using BlazorApp1.Services;
using Microsoft.AspNetCore.Antiforgery;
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

        // Every admin POST must carry the page's anti-forgery token, including buttons that
        // post no other form fields (publish, feature, delete), so other sites cannot trigger them.
        var admin = app.MapGroup("/admin").RequireAuthorization().WithMetadata(new RequireAntiforgeryTokenAttribute());

        app.MapPost("/account/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect("/");
        }).RequireAuthorization().WithMetadata(new RequireAntiforgeryTokenAttribute());

        admin.MapPost("/beats/save", async ([FromForm] BeatForm form, AppDbContext db, BeatFileStore files) =>
        {
            var isNew = form.Id == 0;
            var beat = isNew ? new Beat() : await db.Beats.FindAsync(form.Id);
            if (beat is null) return Results.NotFound();

            var back = isNew ? "/admin/beats/new" : $"/admin/beats/{form.Id}";
            if (string.IsNullOrWhiteSpace(form.Title)) return Results.Redirect($"{back}?error={Uri.EscapeDataString("Title is required.")}");
            if (form.Title.Trim().Length > 100) return Results.Redirect($"{back}?error={Uri.EscapeDataString("Title must be 100 characters or fewer.")}");

            // Reject a bad batch before changing metadata or hiding an existing beat.
            var uploads = new (BeatFileKind Kind, IFormFile? File)[]
            {
                (BeatFileKind.Cover, form.Cover),
                (BeatFileKind.Preview, form.Preview),
                (BeatFileKind.Mp3, form.Mp3),
                (BeatFileKind.Wav, form.Wav),
                (BeatFileKind.Stems, form.Stems)
            };
            foreach (var (kind, file) in uploads)
            {
                if (file is null) continue;
                if (file.Length <= 0)
                    return Results.Redirect($"{back}?error={Uri.EscapeDataString($"{kind} file is empty. Choose a non-empty file.")}");
                if (!BeatFileStore.IsAllowed(kind, file.FileName))
                    return Results.Redirect($"{back}?error={Uri.EscapeDataString($"{kind} file must be one of: {BeatFileStore.AcceptAttribute(kind)}")}");
            }

            beat.Title = form.Title.Trim();
            beat.Description = Clean(form.Description);
            beat.Genre = Clean(form.Genre);
            beat.Mood = Clean(form.Mood);
            beat.Bpm = form.Bpm is > 0 and < 400 ? form.Bpm : null;
            beat.Key = Clean(form.Key);
            beat.Tags = Clean(form.Tags);
            beat.LeasePrice = null; // MP3 Leases use the storewide price.
            beat.ExclusivePrice = form.ExclusivePrice is > 0 ? Math.Round(form.ExclusivePrice.Value, 2) : null;
            // A crash or interrupted upload must leave a draft, never a partial product.
            beat.IsPublished = false;
            beat.IsFeatured = form.IsFeatured;
            beat.Slug = await UniqueSlugAsync(db, beat.Title, beat.Id);

            if (isNew) db.Beats.Add(beat);
            await db.SaveChangesAsync(); // need the Id before saving files

            try
            {
                // Stage every replacement first; keep all old references on a failed batch.
                var cover = form.Cover is not null ? await files.SaveAsync(beat.Id, BeatFileKind.Cover, form.Cover, beat.CoverFile) : beat.CoverFile;
                var preview = form.Preview is not null ? await files.SaveAsync(beat.Id, BeatFileKind.Preview, form.Preview, beat.PreviewFile) : beat.PreviewFile;
                var mp3 = form.Mp3 is not null ? await files.SaveAsync(beat.Id, BeatFileKind.Mp3, form.Mp3, beat.Mp3File) : beat.Mp3File;
                var wav = form.Wav is not null ? await files.SaveAsync(beat.Id, BeatFileKind.Wav, form.Wav, beat.WavFile) : beat.WavFile;
                var stems = form.Stems is not null ? await files.SaveAsync(beat.Id, BeatFileKind.Stems, form.Stems, beat.StemsFile) : beat.StemsFile;
                beat.CoverFile = cover;
                beat.PreviewFile = preview;
                beat.Mp3File = mp3;
                beat.WavFile = wav;
                beat.StemsFile = stems;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                var message = ex is InvalidOperationException ? ex.Message : "The upload could not be saved. Check the files and server storage, then try again.";
                return Results.Redirect($"/admin/beats/{beat.Id}?error={Uri.EscapeDataString("Saved as a draft. " + message)}");
            }

            var readinessError = files.ReadinessError(beat, beat.ExclusivePrice is not null);
            beat.IsPublished = form.IsPublished && (beat.IsSoldExclusive || readinessError is null);
            await db.SaveChangesAsync();
            if (form.IsPublished && !beat.IsSoldExclusive && readinessError is not null)
                return Results.Redirect($"/admin/beats/{beat.Id}?error={Uri.EscapeDataString("Saved as a draft. " + readinessError)}");
            return Results.Redirect($"/admin?saved={Uri.EscapeDataString(beat.Title)}");
        }).WithMetadata(new RequestSizeLimitAttribute(maxUploadBytes))
          .WithFormOptions(multipartBodyLengthLimit: maxUploadBytes);

        admin.MapPost("/beats/{id:int}/delete", async (int id, AppDbContext db, BeatFileStore files) =>
        {
            var beat = await db.Beats.FindAsync(id);
            if (beat is null) return Results.Redirect("/admin");

            if (await db.Orders.AnyAsync(o => o.BeatId == id))
            {
                // Keep pending captures/recovery and existing buyer downloads intact.
                beat.IsPublished = false;
                await db.SaveChangesAsync();
                return Results.Redirect($"/admin?saved={Uri.EscapeDataString(beat.Title + " was unpublished (it has orders, so files are kept for payment recovery and buyers)")}");
            }

            await db.Orders.Where(o => o.BeatId == id).ExecuteDeleteAsync();
            db.Beats.Remove(beat);
            await db.SaveChangesAsync();
            files.DeleteAll(id);
            return Results.Redirect($"/admin?saved={Uri.EscapeDataString(beat.Title + " deleted")}");
        });

        admin.MapPost("/beats/{id:int}/toggle/{field}", async (int id, string field, AppDbContext db, BeatFileStore files) =>
        {
            var beat = await db.Beats.FindAsync(id);
            if (beat is null) return Results.NotFound();
            if (field == "published")
            {
                if (!beat.IsPublished)
                {
                    var error = beat.IsSoldExclusive ? null : files.ReadinessError(beat, beat.ExclusivePrice is not null);
                    if (error is not null) return Results.Redirect($"/admin?error={Uri.EscapeDataString(error)}");
                }
                beat.IsPublished = !beat.IsPublished;
            }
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
