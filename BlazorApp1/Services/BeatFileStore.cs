using BlazorApp1.Data;
using Microsoft.Extensions.Options;

namespace BlazorApp1.Services;

public enum BeatFileKind
{
    Cover,
    Preview,
    Mp3,
    Wav,
    Stems
}

/// <summary>
/// Stores uploaded beat files on disk, outside wwwroot so full-quality files can only be
/// reached through the paid download endpoint.
/// </summary>
public class BeatFileStore
{
    private static readonly Dictionary<BeatFileKind, string[]> AllowedExtensions = new()
    {
        [BeatFileKind.Cover] = [".jpg", ".jpeg", ".png", ".webp"],
        [BeatFileKind.Preview] = [".mp3", ".m4a", ".wav"],
        [BeatFileKind.Mp3] = [".mp3"],
        [BeatFileKind.Wav] = [".wav"],
        [BeatFileKind.Stems] = [".zip", ".rar", ".7z"],
    };

    private readonly string _root;

    public BeatFileStore(IOptions<StorageOptions> options, IWebHostEnvironment env)
    {
        var root = options.Value.Root;
        _root = Path.Combine(Path.IsPathRooted(root) ? root : Path.Combine(env.ContentRootPath, root), "uploads");
        Directory.CreateDirectory(_root);
    }

    public static string AcceptAttribute(BeatFileKind kind) => string.Join(",", AllowedExtensions[kind]);

    public static bool IsAllowed(BeatFileKind kind, string fileName) =>
        AllowedExtensions[kind].Contains(Path.GetExtension(fileName).ToLowerInvariant());

    /// <summary>
    /// Saves a new file version. Previous versions are retained so a failed batch
    /// or database save cannot remove files that existing orders still reference.
    /// </summary>
    public async Task<string> SaveAsync(int beatId, BeatFileKind kind, IFormFile file, string? previousFile)
    {
        if (file.Length <= 0)
            throw new InvalidOperationException($"{kind} file is empty. Choose a non-empty file.");
        if (!IsAllowed(kind, file.FileName))
            throw new InvalidOperationException($"{kind} file must be one of: {AcceptAttribute(kind)}");

        var dir = BeatDir(beatId);
        Directory.CreateDirectory(dir);

        var fileName = $"{kind.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}{Path.GetExtension(file.FileName).ToLowerInvariant()}";
        await using (var stream = File.Create(Path.Combine(dir, fileName)))
        {
            await file.CopyToAsync(stream);
            if (stream.Length != file.Length)
                throw new IOException("The upload did not finish. Please choose the file and try again.");
        }

        return fileName;
    }

    /// <summary>Returns the missing deliverables for a license, or null when it is ready to sell.</summary>
    public string? ReadinessError(Beat beat, bool exclusive)
    {
        var missing = new List<string>();
        if (!HasNonEmptyFile(beat.Id, beat.PreviewFile)) missing.Add("tagged preview");
        if (!HasNonEmptyFile(beat.Id, beat.Mp3File)) missing.Add("untagged MP3");
        if (!HasNonEmptyFile(beat.Id, beat.WavFile)) missing.Add("untagged WAV");
        if (exclusive && !HasNonEmptyFile(beat.Id, beat.StemsFile)) missing.Add("track stems");
        return missing.Count == 0 ? null : $"Upload a non-empty {JoinList(missing)} before publishing or selling this license.";
    }

    private static string JoinList(List<string> items) => items.Count switch
    {
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => string.Join(", ", items[..^1]) + ", and " + items[^1]
    };

    private bool HasNonEmptyFile(int beatId, string? fileName)
    {
        var path = GetPath(beatId, fileName);
        if (path is null) return false;
        try
        {
            return new FileInfo(path).Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public string? GetPath(int beatId, string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return null;
        var path = Path.Combine(BeatDir(beatId), Path.GetFileName(fileName));
        return File.Exists(path) ? path : null;
    }

    public void Delete(int beatId, string? fileName)
    {
        var path = GetPath(beatId, fileName);
        if (path is not null) File.Delete(path);
    }

    public void DeleteAll(int beatId)
    {
        var dir = BeatDir(beatId);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    private string BeatDir(int beatId) => Path.Combine(_root, beatId.ToString());
}
