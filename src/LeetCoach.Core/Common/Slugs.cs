using System.Text;

namespace LeetCoach.Core.Common;

/// <summary>URL-friendly keys for Patterns and Problems: lowercase ASCII letters and digits separated by single hyphens.</summary>
public static class Slugs
{
    public const int MaxLength = 50;

    /// <summary>A slug made from free text, or <paramref name="fallback"/> if the text has no letters or digits.</summary>
    public static string From(string? text, string fallback)
    {
        var builder = new StringBuilder();
        foreach (var c in (text ?? "").Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length > MaxLength)
        {
            slug = slug[..MaxLength].Trim('-');
        }

        return slug.Length == 0 ? fallback : slug;
    }

    /// <summary>The slug itself if it's free, otherwise the first of slug-2, slug-3, … that is.</summary>
    public static string Unique(string slug, IReadOnlySet<string> taken)
    {
        var candidate = slug;
        for (var n = 2; taken.Contains(candidate); n++)
        {
            candidate = $"{slug}-{n}";
        }

        return candidate;
    }
}
