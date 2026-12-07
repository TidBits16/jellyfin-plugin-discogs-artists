namespace Jellyfin.Plugin.DiscogsArtists.Library;

/// <summary>
/// A release chosen by one provider, reduced to the artist names the library can store.
/// </summary>
public sealed class IdentifiedRelease
{
    /// <summary>
    /// Gets or sets the provider id, such as discogs.
    /// </summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the provider's release id.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the release title.
    /// </summary>
    public string? Title { get; set; }

    /// <summary>
    /// Gets or sets the album artists.
    /// </summary>
    public IReadOnlyList<string> AlbumArtists { get; set; } = [];

    /// <summary>
    /// Gets or sets the tracks on the release.
    /// </summary>
    public IReadOnlyList<IdentifiedTrack> Tracks { get; set; } = [];

    /// <summary>
    /// Gets or sets the release year.
    /// </summary>
    public int? Year { get; set; }

    /// <summary>
    /// Gets or sets the public page for this release.
    /// </summary>
    public string? Url { get; set; }
}

/// <summary>
/// One track on an identified release.
/// </summary>
/// <param name="Title">Track title.</param>
/// <param name="Artists">Artists credited on the track.</param>
public sealed record IdentifiedTrack(string? Title, IReadOnlyList<string> Artists);
