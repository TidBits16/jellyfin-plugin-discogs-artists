using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.DiscogsArtists.Discogs;

/// <summary>
/// Turns Discogs artist credits into the separate names Jellyfin should store.
/// </summary>
public static partial class ArtistCredits
{
    /// <summary>
    /// Discogs appends " (2)" when two artists share a name. That suffix is not part of the credit.
    /// </summary>
    [GeneratedRegex(@"\s\(\d+\)$", RegexOptions.CultureInvariant)]
    private static partial Regex DiscogsDisambiguation();

    [GeneratedRegex(@"\[/?[a-z]+(?:=[^\]]*)?\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiscogsMarkup();

    /// <summary>
    /// Removes a Discogs disambiguation suffix such as " (2)".
    /// </summary>
    /// <param name="value">A Discogs name.</param>
    /// <returns>The name without that suffix.</returns>
    public static string CleanLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return DiscogsDisambiguation().Replace(value.Trim(), string.Empty).Trim();
    }

    /// <summary>
    /// Turns a Discogs biography into plain text.
    /// </summary>
    /// <param name="profile">The profile field.</param>
    /// <returns>Text safe to store as an overview.</returns>
    public static string CleanProfile(string? profile)
    {
        if (string.IsNullOrWhiteSpace(profile))
        {
            return string.Empty;
        }

        var text = DiscogsMarkup().Replace(profile, string.Empty);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join('\n', lines).Trim();
    }

    /// <summary>
    /// Reads one credit's display name. The join phrase is not part of the name.
    /// </summary>
    /// <param name="credit">Discogs artist credit.</param>
    /// <returns>The artist name to store.</returns>
    public static string DisplayName(DiscogsArtistCredit credit)
    {
        var raw = string.IsNullOrWhiteSpace(credit.Anv) ? credit.Name : credit.Anv;
        return CleanLabel(raw);
    }

    /// <summary>
    /// Lists each artist once, in credit order.
    /// </summary>
    /// <param name="credits">Discogs credits.</param>
    /// <returns>Separate artist names.</returns>
    public static IReadOnlyList<string> Names(IEnumerable<DiscogsArtistCredit>? credits)
    {
        if (credits is null)
        {
            return [];
        }

        var names = new List<string>();
        foreach (var credit in credits)
        {
            AddDistinct(names, DisplayName(credit));
        }

        return names;
    }

    /// <summary>
    /// Rebuilds the single string Jellyfin would have stored, so it can be compared with the library credit.
    /// </summary>
    /// <param name="credits">Discogs credits.</param>
    /// <returns>The joined credit.</returns>
    public static string JoinedDisplay(IEnumerable<DiscogsArtistCredit>? credits)
    {
        if (credits is null)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var credit in credits)
        {
            var name = DisplayName(credit);
            if (name.Length == 0)
            {
                continue;
            }

            builder.Append(name);
            if (!string.IsNullOrEmpty(credit.Join))
            {
                builder.Append(credit.Join);
            }
            else
            {
                builder.Append(' ');
            }
        }

        return builder.ToString().Trim();
    }

    /// <summary>
    /// Characters Jellyfin uses when it stores several artists in one name. Discogs supplies the real names.
    /// </summary>
    public const string CombinedSeparators = ";";

    /// <summary>
    /// Splits a library credit on the configured separator characters.
    /// </summary>
    /// <param name="value">Artist string from Jellyfin.</param>
    /// <param name="separators">Separator characters. Whitespace is ignored.</param>
    /// <returns>The pieces, or the original name when it contains no separator.</returns>
    public static IReadOnlyList<string> Split(string? value, string? separators)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var normalized = Normalize(value);
        var chars = SeparatorChars(separators);
        if (chars.Length == 0 || normalized.IndexOfAny(chars) < 0)
        {
            return [normalized.Trim()];
        }

        return normalized.Split(chars, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>
    /// Returns true when the name still contains a configured separator.
    /// </summary>
    /// <param name="value">Artist name.</param>
    /// <param name="separators">Separator characters.</param>
    /// <returns>True when the name is a combined credit.</returns>
    public static bool IsCombined(string? value, string? separators)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var chars = SeparatorChars(separators);
        return chars.Length > 0 && Normalize(value).IndexOfAny(chars) >= 0;
    }

    /// <summary>
    /// Expands combined entries in place and leaves names that are already separate.
    /// </summary>
    /// <param name="current">Names currently stored on the item.</param>
    /// <param name="proposed">Names that should replace one combined credit.</param>
    /// <param name="separators">Separator characters.</param>
    /// <returns>The artist list to save.</returns>
    public static IReadOnlyList<string> ExpandCombined(IReadOnlyList<string> current, IReadOnlyList<string> proposed, string? separators)
    {
        if (current.Count == 0)
        {
            return proposed;
        }

        if (!current.Any(name => IsCombined(name, separators)))
        {
            return current;
        }

        var expanded = new List<string>();
        foreach (var name in current)
        {
            if (!IsCombined(name, separators))
            {
                AddDistinct(expanded, name);
                continue;
            }

            foreach (var proposedName in proposed)
            {
                AddDistinct(expanded, proposedName);
            }
        }

        return expanded.Count == 0 ? current : expanded;
    }

    /// <summary>
    /// Scores a Discogs search hit against the album and artist tokens already in the library.
    /// </summary>
    /// <param name="album">Album name.</param>
    /// <param name="artistTokens">Artist pieces used for the search.</param>
    /// <param name="resultTitle">Discogs search title.</param>
    /// <param name="formats">Discogs formats.</param>
    /// <returns>A score. Zero means the album name was not in the hit.</returns>
    public static int ScoreSearch(string album, IReadOnlyList<string> artistTokens, string? resultTitle, IReadOnlyList<string>? formats)
    {
        var foldedAlbum = Fold(album);
        var foldedTitle = Fold(resultTitle);
        if (foldedAlbum.Length < 2 || !foldedTitle.Contains(foldedAlbum, StringComparison.Ordinal))
        {
            return 0;
        }

        var score = 50;
        foreach (var artist in artistTokens)
        {
            var foldedArtist = Fold(artist);
            if (foldedArtist.Length > 1 && foldedTitle.Contains(foldedArtist, StringComparison.Ordinal))
            {
                score += 15;
            }
        }

        if (formats is not null)
        {
            if (formats.Any(format => format.Contains("Album", StringComparison.OrdinalIgnoreCase)))
            {
                score += 10;
            }

            if (formats.Any(format => format.Contains("Single", StringComparison.OrdinalIgnoreCase)))
            {
                score -= 5;
            }
        }

        return score;
    }

    /// <summary>
    /// Decides how well a release matches the library album.
    /// </summary>
    /// <param name="album">Album name.</param>
    /// <param name="currentArtists">Artists currently stored.</param>
    /// <param name="release">Discogs release.</param>
    /// <param name="proposed">Artist names taken from the release.</param>
    /// <returns>"high", "medium", or "none".</returns>
    public static string Confidence(string album, IReadOnlyList<string> currentArtists, DiscogsRelease release, IReadOnlyList<string> proposed)
    {
        if (proposed.Count == 0 || !AlbumMatches(album, release.Title))
        {
            return "none";
        }

        var currentFold = Fold(string.Join(' ', currentArtists));
        var hits = proposed.Count(name =>
        {
            var folded = Fold(name);
            return folded.Length > 1 && currentFold.Contains(folded, StringComparison.Ordinal);
        });

        if (hits == proposed.Count)
        {
            return "high";
        }

        var joined = Fold(JoinedDisplay(release.Artists));
        if (joined.Length > 0 && (joined == currentFold || currentFold.Contains(joined, StringComparison.Ordinal) || joined.Contains(currentFold, StringComparison.Ordinal)))
        {
            return "high";
        }

        return hits > 0 ? "medium" : "none";
    }

    /// <summary>
    /// Decides how well a release title and artist list match the library album.
    /// </summary>
    /// <param name="album">Album name.</param>
    /// <param name="releaseTitle">Title from the provider.</param>
    /// <param name="currentArtists">Artists currently stored.</param>
    /// <param name="proposed">Artist names taken from the release.</param>
    /// <returns>"high", "medium", or "none".</returns>
    public static string MatchConfidence(string album, string? releaseTitle, IReadOnlyList<string> currentArtists, IReadOnlyList<string> proposed)
    {
        if (proposed.Count == 0 || !AlbumMatches(album, releaseTitle))
        {
            return "none";
        }

        var currentFold = Fold(string.Join(' ', currentArtists));
        var hits = proposed.Count(name =>
        {
            var folded = Fold(name);
            return folded.Length > 1 && currentFold.Contains(folded, StringComparison.Ordinal);
        });

        if (hits == proposed.Count)
        {
            return "high";
        }

        var joined = Fold(string.Join(' ', proposed));
        if (joined.Length > 0 && (joined == currentFold || currentFold.Contains(joined, StringComparison.Ordinal) || joined.Contains(currentFold, StringComparison.Ordinal)))
        {
            return "high";
        }

        return hits > 0 ? "medium" : "none";
    }

    /// <summary>
    /// Reads a release year from a Discogs date.
    /// </summary>
    /// <param name="released">The released field.</param>
    /// <returns>The year, when the value starts with one.</returns>
    public static int? Year(string? released)
    {
        if (string.IsNullOrWhiteSpace(released) || released.Length < 4)
        {
            return null;
        }

        return int.TryParse(released.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            ? year
            : null;
    }

    /// <summary>
    /// Folds a name down to letters and digits so "; " and capitalization do not matter.
    /// </summary>
    /// <param name="value">Any label.</param>
    /// <returns>The folded value.</returns>
    public static string Fold(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var chars = value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray();
        return new string(chars);
    }

    /// <summary>
    /// Returns true when two name lists are the same, ignoring order and case.
    /// </summary>
    /// <param name="left">First list.</param>
    /// <param name="right">Second list.</param>
    /// <returns>True when they contain the same names.</returns>
    public static bool SameArtists(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var folded = right.Select(Fold).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var other = left.Select(Fold).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        return folded.SequenceEqual(other, StringComparer.Ordinal);
    }

    private static bool AlbumMatches(string album, string? releaseTitle)
    {
        var foldedAlbum = Fold(album);
        var foldedTitle = Fold(releaseTitle);
        if (foldedAlbum.Length < 2 || foldedTitle.Length == 0)
        {
            return false;
        }

        return foldedTitle.Contains(foldedAlbum, StringComparison.Ordinal)
            || foldedAlbum.Contains(foldedTitle, StringComparison.Ordinal);
    }

    private static string Normalize(string value)
    {
        return value.Replace('；', ';').Replace('／', '/').Trim();
    }

    private static char[] SeparatorChars(string? separators)
    {
        var source = string.IsNullOrWhiteSpace(separators) ? ";" : separators;
        return source.Where(character => !char.IsWhiteSpace(character)).Distinct().ToArray();
    }

    private static void AddDistinct(List<string> names, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var trimmed = name.Trim();
        if (names.Any(existing => string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        names.Add(trimmed);
    }
}
