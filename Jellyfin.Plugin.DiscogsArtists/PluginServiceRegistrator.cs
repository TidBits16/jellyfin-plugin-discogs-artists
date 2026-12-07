using Jellyfin.Plugin.DiscogsArtists.Discogs;
using Jellyfin.Plugin.DiscogsArtists.LastFm;
using Jellyfin.Plugin.DiscogsArtists.Library;
using Jellyfin.Plugin.DiscogsArtists.MusicBrainz;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.DiscogsArtists;

/// <summary>
/// Registers the Discogs client and the library preview service.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<DiscogsClient>();
        serviceCollection.AddSingleton<MusicBrainzClient>();
        serviceCollection.AddSingleton<LastFmClient>();
        serviceCollection.AddSingleton<ArtistLibraryService>();
    }
}
