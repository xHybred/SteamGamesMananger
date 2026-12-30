using System.Globalization;
using System.Text;

namespace Sgm.Core.Text;

/// <summary>Comparison-friendly title / name normalization shared by scanners and UI.</summary>
public static class TitleNormalizer
{
    /// <summary>Store wording that doesn't change which game a title refers to.</summary>
    private static readonly string[] EditionSuffixes =
    {
        "for windows 10", "for windows 11", "for windows", "windows 10 edition", "windows edition", "windows",
        "for pc", "pc edition", "pc",
        "standard edition", "game of the year edition", "goty edition", "goty",
        "digital deluxe edition", "deluxe edition", "gold edition", "ultimate edition",
        "complete edition", "premium edition", "launch edition",
        "game preview", "early access",
    };

    /// <summary>
    /// Lowercase words in any script, without accents, apostrophes or trademark signs.
    /// Falls back to the trimmed title when nothing is left, so two symbol-only titles never match.
    /// </summary>
    public static string Normalize(string title)
    {
        var sb = new StringBuilder(title.Length);
        var gap = false;
        foreach (var c in title.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c))
            {
                if (gap && sb.Length > 0)
                    sb.Append(' ');
                gap = false;
                sb.Append(char.ToLowerInvariant(c));
            }
            else if (c == '&')
            {
                if (sb.Length > 0)
                    sb.Append(' ');
                sb.Append("and");
                gap = true;
            }
            else if (!IsIgnored(c))
            {
                gap = true;
            }
        }

        return sb.Length > 0 ? sb.ToString().Normalize(NormalizationForm.FormC) : title.Trim().ToLowerInvariant();
    }

    private static bool IsIgnored(char c)
        => c is '\'' or '\u2019' or '\u2018' or '`' or '\u2122' or '\u00AE' or '\u00A9'
           || char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;

    /// <summary>The normalized title without edition or platform wording.</summary>
    public static string WithoutEdition(string title)
    {
        var value = Normalize(title);
        for (var trimmed = true; trimmed;)
        {
            trimmed = false;
            foreach (var suffix in EditionSuffixes)
            {
                if (value.Length > suffix.Length + 1
                    && value.EndsWith(suffix, StringComparison.Ordinal)
                    && value[^(suffix.Length + 1)] == ' ')
                {
                    value = value[..^(suffix.Length + 1)];
                    trimmed = true;
                    break;
                }
            }
        }
        return value;
    }

    /// <summary>
    /// Index of the candidate naming the same game, or -1. An exact title wins over one
    /// that only differs by edition wording.
    /// </summary>
    public static int FindMatch(string title, IReadOnlyList<string> candidates)
    {
        var want = Normalize(title);
        if (want.Length == 0)
            return -1;
        for (var i = 0; i < candidates.Count; i++)
            if (Normalize(candidates[i]) == want)
                return i;

        var loose = WithoutEdition(title);
        for (var i = 0; i < candidates.Count; i++)
            if (WithoutEdition(candidates[i]) == loose)
                return i;
        return -1;
    }

    /// <summary>The title as a store search term: no trademark signs, single spaces.</summary>
    public static string SearchTerm(string title)
        => string.Join(' ', title.Replace("\u2122", "").Replace("\u00AE", "").Replace("\u00A9", "")
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
