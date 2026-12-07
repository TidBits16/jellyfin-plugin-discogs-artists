using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.DiscogsArtists.Configuration;

/// <summary>
/// Settings for the Discogs artist plugin.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the Discogs personal access token.
    /// </summary>
    public string DiscogsToken { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether preview only considers credits that contain a separator.
    /// </summary>
    public bool OnlyCombinedCredits { get; set; } = true;

    /// <summary>
    /// Gets or sets the characters that mark a combined credit, such as ";".
    /// </summary>
    public string Separators { get; set; } = ";";

    /// <summary>
    /// Gets or sets how many albums one preview or apply pass will visit.
    /// </summary>
    public int MaxAlbums { get; set; } = 40;

    /// <summary>
    /// Gets or sets how many album lookups run at once. Each worker waits on Discogs, so this is also the thread count.
    /// </summary>
    public int Workers { get; set; } = 1;
}
