using System.Globalization;
using Jellyfin.Plugin.DiscogsArtists.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.DiscogsArtists;

/// <summary>
/// Looks up tracks on Discogs and updates their artist data.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Application paths.</param>
    /// <param name="xmlSerializer">XML serializer used for the plugin configuration file.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>
    /// Gets the current plugin instance.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "Jellyfin Genres";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("20557b17-a8fd-4f30-bf65-94e06c219fa7");

    /// <summary>
    /// Gets the folder that stores provider lookups between runs.
    /// </summary>
    /// <returns>The cache directory.</returns>
    public string GetCacheDirectory()
    {
        var directory = Path.Combine(ApplicationPaths.DataPath, "jellyfin-genres");
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>
    /// Gets the file that stores Discogs lookups between runs.
    /// </summary>
    /// <returns>The cache file path.</returns>
    public string GetDiscogsCacheFile()
    {
        return Path.Combine(GetCacheDirectory(), "discogs-cache.json");
    }

    /// <inheritdoc />
    public override string Description => "Looks up tracks on Discogs and updates their artist data.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = "DiscogsArtists",
                DisplayName = "Jellyfin Genres",
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.configPage.html", GetType().Namespace)
            }
        ];
    }
}
