namespace Jellyfin.Plugin.DiscogsArtists.Library;

/// <summary>
/// One album shown in the plugin settings while a pass is running.
/// </summary>
public sealed class ArtistPreviewRow
{
    /// <summary>
    /// Gets or sets which action produced the row: "music" or "artist".
    /// </summary>
    public string Kind { get; set; } = "music";

    /// <summary>
    /// Gets or sets the Jellyfin album id. Manual lookups leave this empty.
    /// </summary>
    public Guid? ItemId { get; set; }

    /// <summary>
    /// Gets or sets the album or artist name shown in the preview.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the album name.
    /// </summary>
    public string Album { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the artists Jellyfin has stored.
    /// </summary>
    public List<string> CurrentArtists { get; set; } = [];

    /// <summary>
    /// Gets or sets the artists Discogs (or a local separator split) would store instead.
    /// </summary>
    public List<string> ProposedArtists { get; set; } = [];

    /// <summary>
    /// Gets or sets the release year from Discogs.
    /// </summary>
    public int? Year { get; set; }

    /// <summary>
    /// Gets or sets genres and styles from Discogs. These are shown only; they are not written.
    /// </summary>
    public List<string> Genres { get; set; } = [];

    /// <summary>
    /// Gets or sets the Discogs release page.
    /// </summary>
    public string? DiscogsUrl { get; set; }

    /// <summary>
    /// Gets or sets a cover or artist thumbnail from Discogs.
    /// </summary>
    public string? CoverUrl { get; set; }

    /// <summary>
    /// Gets or sets the full image to save when the library item has none.
    /// </summary>
    public string? ImageUrl { get; set; }

    /// <summary>
    /// Gets or sets the Discogs biography to store when the artist overview is empty.
    /// </summary>
    public string? Profile { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether Jellyfin already has a primary image.
    /// </summary>
    public bool HasImage { get; set; }

    /// <summary>
    /// Gets or sets the Discogs artist id when an artist page was chosen.
    /// </summary>
    public int? DiscogsArtistId { get; set; }

    /// <summary>
    /// Gets or sets the provider that identified this row.
    /// </summary>
    public string Provider { get; set; } = "discogs";

    /// <summary>
    /// Gets or sets the provider's release id.
    /// </summary>
    public string? ProviderReleaseId { get; set; }

    /// <summary>
    /// Gets or sets the Discogs release id when a release was chosen.
    /// </summary>
    public int? DiscogsReleaseId { get; set; }

    /// <summary>
    /// Gets or sets the match quality: high, medium, local, or none.
    /// </summary>
    public string Confidence { get; set; } = "none";

    /// <summary>
    /// Gets or sets a short explanation of the row.
    /// </summary>
    public string Note { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the proposed artists differ from the stored ones.
    /// </summary>
    public bool Changed { get; set; }
}

/// <summary>
/// The live state of a preview or apply pass.
/// </summary>
public sealed class PreviewState
{
    /// <summary>
    /// Gets or sets a value indicating whether a pass is still running.
    /// </summary>
    public bool Running { get; set; }

    /// <summary>
    /// Gets or sets the pass kind: idle, preview, or apply.
    /// </summary>
    public string Mode { get; set; } = "idle";

    /// <summary>
    /// Gets or sets which action the rows belong to: "music" or "artists".
    /// </summary>
    public string Target { get; set; } = "music";

    /// <summary>
    /// Gets or sets the album currently being looked up or updated.
    /// </summary>
    public string Current { get; set; } = "Idle.";

    /// <summary>
    /// Gets or sets how many albums have been finished.
    /// </summary>
    public int Completed { get; set; }

    /// <summary>
    /// Gets or sets how many albums are in this pass.
    /// </summary>
    public int Total { get; set; }

    /// <summary>
    /// Gets or sets a fatal error for the whole pass.
    /// </summary>
    public string? Error { get; set; }

    /// <summary>
    /// Gets or sets the rows finished so far.
    /// </summary>
    public List<ArtistPreviewRow> Results { get; set; } = [];
}

/// <summary>
/// Albums the settings page asked to update.
/// </summary>
public sealed class ApplyRequest
{
    /// <summary>
    /// Gets or sets the album ids to update.
    /// </summary>
    public List<Guid> ItemIds { get; set; } = [];
}
