namespace BlazorApp1.Data;

public class Beat
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";
    public string? Description { get; set; }
    public string? Genre { get; set; }
    public string? Mood { get; set; }
    public int? Bpm { get; set; }
    public string? Key { get; set; }

    /// <summary>Comma-separated tags, e.g. "dark, trap, 808".</summary>
    public string? Tags { get; set; }

    /// <summary>Legacy per-beat price. Current MP3 Leases use the storewide price.</summary>
    public decimal? LeasePrice { get; set; }

    /// <summary>Price for full exclusive rights. Null = "contact for price".</summary>
    public decimal? ExclusivePrice { get; set; }

    public bool IsPublished { get; set; } = true;
    public bool IsFeatured { get; set; }

    /// <summary>Set once an exclusive sells; the beat stays visible as Sold but cannot be bought again.</summary>
    public bool IsSoldExclusive { get; set; }

    public int PlayCount { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    // Stored file names (relative to the beat's upload folder). Null = not uploaded.
    public string? CoverFile { get; set; }
    public string? PreviewFile { get; set; }
    public string? Mp3File { get; set; }
    public string? WavFile { get; set; }
    public string? StemsFile { get; set; }

    public IEnumerable<string> TagList =>
        (Tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public bool IsAvailable => IsPublished && !IsSoldExclusive;
}
