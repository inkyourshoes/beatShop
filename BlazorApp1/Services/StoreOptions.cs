namespace BlazorApp1.Services;

/// <summary>Branding and contact info for the store. Edit the "Store" section in appsettings.json.</summary>
public class StoreOptions
{
    public string Name { get; set; } = "Beat Store";

    /// <summary>What the beat catalog is called on the site.</summary>
    public string CatalogName { get; set; } = "Beats";
    public string ProducerName { get; set; } = "Producer";
    public string Tagline { get; set; } = "Premium beats for serious artists.";
    public string About { get; set; } = "";
    public string? AboutTagline { get; set; }
    public string? ContactEmail { get; set; }
    public string? Instagram { get; set; }
    public string? YouTube { get; set; }
    public string? TikTok { get; set; }
    public string? Twitter { get; set; }
    public string Currency { get; set; } = "USD";

    /// <summary>Storewide MP3 Lease price, including MP3 and WAV delivery.</summary>
    public decimal DefaultLeasePrice { get; set; } = 27.99m;

    /// <summary>Optional photo for the hero (e.g. "images/studio.jpg" in wwwroot). Empty = illustrated mixer.</summary>
    public string? HeroImage { get; set; }
}

public class AdminOptions
{
    public string Username { get; set; } = "admin";

    /// <summary>
    /// Set via environment variable Admin__Password or user-secrets. Never commit a real password.
    /// If empty, the admin panel is disabled.
    /// </summary>
    public string Password { get; set; } = "";
}

public class StorageOptions
{
    /// <summary>Folder for the database and uploaded audio. Relative paths are under the app's content root.</summary>
    public string Root { get; set; } = "App_Data";

    public long MaxUploadMegabytes { get; set; } = 500;
}
