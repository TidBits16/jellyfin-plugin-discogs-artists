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
    /// Gets or sets the Last.fm API key.
    /// </summary>
    public string LastFmApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how many album lookups run at once. Each worker waits on Discogs, so this is also the thread count.
    /// </summary>
    public int Workers { get; set; } = 1;

    /// <summary>
    /// Gets or sets provider ids from first choice to last, separated by commas.
    /// </summary>
    public string ProviderOrder { get; set; } = "discogs,musicbrainz,lastfm";

    /// <summary>
    /// Gets or sets the checked provider ids, separated by commas. Discogs starts on.
    /// </summary>
    public string EnabledProviders { get; set; } = "discogs";
}
