using System.Text;
using System.Text.RegularExpressions;

namespace BlazorApp1.Services;

public static partial class Slug
{
    public static string From(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD).ToLowerInvariant();
        var slug = NonAlphanumeric().Replace(normalized, "-").Trim('-');
        return string.IsNullOrEmpty(slug) ? "beat" : slug;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlphanumeric();
}
