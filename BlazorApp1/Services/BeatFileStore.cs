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

    /// <summary>Saves the upload and returns the stored file name. Replaces any previous file of the same kind.</summary>
    public async Task<string> SaveAsync(int beatId, BeatFileKind kind, IFormFile file, string? previousFile)
    {
        if (!IsAllowed(kind, file.FileName))
            throw new InvalidOperationException($"{kind} file must be one of: {AcceptAttribute(kind)}");

        var dir = BeatDir(beatId);
        Directory.CreateDirectory(dir);

        var fileName = $"{kind.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}{Path.GetExtension(file.FileName).ToLowerInvariant()}";
        await using (var stream = File.Create(Path.Combine(dir, fileName)))
        {
            await file.CopyToAsync(stream);
        }

        Delete(beatId, previousFile);
        return fileName;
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
