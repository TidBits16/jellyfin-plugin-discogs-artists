namespace Jellyfin.Plugin.DiscogsArtists.Configuration;

/// <summary>
/// The sources the settings page can turn on and reorder.
/// </summary>
public static class MetadataProviders
{
    /// <summary>
    /// Providers in the default order. Discogs starts enabled.
    /// </summary>
    public static readonly (string Id, string Name, bool Enabled)[] Defaults =
    [
        ("discogs", "Discogs", true),
        ("musicbrainz", "MusicBrainz", false),
        ("lastfm", "Last.fm", false)
    ];

    /// <summary>
    /// Reads the saved order, appending any provider the config does not mention yet.
    /// </summary>
    /// <param name="configuration">Plugin settings.</param>
    /// <returns>Provider ids from first choice to last.</returns>
    public static IReadOnlyList<string> Order(PluginConfiguration configuration)
    {
        var known = Defaults.Select(provider => provider.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var order = Split(configuration.ProviderOrder).Where(known.Contains).ToList();
        foreach (var provider in Defaults)
        {
            if (!order.Contains(provider.Id, StringComparer.OrdinalIgnoreCase))
            {
                order.Add(provider.Id);
            }
        }

        return order;
    }

    /// <summary>
    /// Reads which providers are checked, in the saved order.
    /// </summary>
    /// <param name="configuration">Plugin settings.</param>
    /// <returns>Enabled provider ids.</returns>
    public static IReadOnlyList<string> Enabled(PluginConfiguration configuration)
    {
        var enabled = Split(string.IsNullOrWhiteSpace(configuration.EnabledProviders) ? "discogs" : configuration.EnabledProviders)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Order(configuration).Where(enabled.Contains).ToList();
    }

    private static IEnumerable<string> Split(string? value)
    {
        return (value ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(id => id.ToLowerInvariant());
    }
}
