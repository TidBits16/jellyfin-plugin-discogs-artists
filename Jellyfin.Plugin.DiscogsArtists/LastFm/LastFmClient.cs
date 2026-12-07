using System.Net.Http.Headers;
using System.Text.Json;
using Jellyfin.Plugin.DiscogsArtists.Discogs;
using Jellyfin.Plugin.DiscogsArtists.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DiscogsArtists.LastFm;

/// <summary>
/// Looks up an album on Last.fm. Requests need the API key from the plugin settings.
/// </summary>
public sealed class LastFmClient
{
    private const string UserAgent = "JellyfinGenres/1.0.16.0 (+https://jellyfin.org)";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly ILogger<LastFmClient> _logger;
    private readonly Dictionary<string, IdentifiedRelease?> _queries = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="LastFmClient"/> class.
    /// </summary>
    /// <param name="logger">Logger.</param>
    public LastFmClient(ILogger<LastFmClient> logger)
    {
        _logger = logger;
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        Load();
    }

    /// <summary>
    /// Finds album credits on Last.fm.
    /// </summary>
    /// <param name="album">Album name.</param>
    /// <param name="currentArtists">Artists currently stored.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The release, or null when Last.fm has no close album or no API key is saved.</returns>
    public async Task<IdentifiedRelease?> MatchAsync(string album, IReadOnlyList<string> currentArtists, CancellationToken cancellationToken)
    {
        var key = ApiKey();
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(album))
        {
            return null;
        }

        var artist = currentArtists.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? string.Empty;
        var cacheKey = ArtistCredits.Fold(album) + "|" + ArtistCredits.Fold(artist);
        lock (_queries)
        {
            if (_queries.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }
        }

        var url = "https://ws.audioscrobbler.com/2.0/?method=album.getinfo"
            + "&api_key=" + Uri.EscapeDataString(key)
            + "&album=" + Uri.EscapeDataString(album)
            + "&autocorrect=1&format=json";
        if (!string.IsNullOrWhiteSpace(artist))
        {
            url += "&artist=" + Uri.EscapeDataString(artist);
        }

        IdentifiedRelease? release = null;
        using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            release = ReadAlbum(document.RootElement);
            if (release is not null
                && ArtistCredits.MatchConfidence(album, release.Title, currentArtists, release.AlbumArtists) is not ("high" or "medium"))
            {
                release = null;
            }
        }
        else
        {
            _logger.LogInformation("Last.fm returned HTTP {Status}", (int)response.StatusCode);
        }

        lock (_queries)
        {
            _queries[cacheKey] = release;
            Save();
        }

        return release;
    }

    /// <summary>
    /// Deletes saved Last.fm lookups.
    /// </summary>
    public void ClearCache()
    {
        lock (_queries)
        {
            _queries.Clear();
            var path = CacheFile();
            if (path is not null && File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private static IdentifiedRelease? ReadAlbum(JsonElement root)
    {
        if (!root.TryGetProperty("album", out var album))
        {
            return null;
        }

        var artist = ReadName(album, "artist");
        var albumArtists = string.IsNullOrWhiteSpace(artist) ? [] : new List<string> { artist.Trim() };
        var tracks = new List<IdentifiedTrack>();
        if (album.TryGetProperty("tracks", out var tracksElement)
            && tracksElement.TryGetProperty("track", out var trackElement))
        {
            if (trackElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var track in trackElement.EnumerateArray())
                {
                    tracks.Add(ReadTrack(track, albumArtists));
                }
            }
            else if (trackElement.ValueKind == JsonValueKind.Object)
            {
                tracks.Add(ReadTrack(trackElement, albumArtists));
            }
        }

        var id = album.TryGetProperty("mbid", out var mbid) ? mbid.GetString() : null;
        if (string.IsNullOrWhiteSpace(id))
        {
            id = ArtistCredits.Fold(Text(album, "name")) + "|" + ArtistCredits.Fold(artist);
        }

        return new IdentifiedRelease
        {
            Provider = "lastfm",
            Id = id,
            Title = Text(album, "name"),
            AlbumArtists = albumArtists,
            Tracks = tracks,
            Url = Text(album, "url")
        };
    }

    private static IdentifiedTrack ReadTrack(JsonElement track, IReadOnlyList<string> albumArtists)
    {
        var name = ReadName(track, "artist");
        var artists = string.IsNullOrWhiteSpace(name) ? albumArtists : new List<string> { name.Trim() };
        return new IdentifiedTrack(Text(track, "name"), artists);
    }

    private static string? ReadName(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return value.ValueKind == JsonValueKind.Object ? Text(value, "name") : null;
    }

    private static string? Text(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static string ApiKey()
    {
        return Plugin.Instance?.Configuration.LastFmApiKey.Trim() ?? string.Empty;
    }

    private void Load()
    {
        var path = CacheFile();
        if (path is null || !File.Exists(path))
        {
            return;
        }

        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, IdentifiedRelease?>>(File.ReadAllText(path), JsonOptions);
            if (saved is null)
            {
                return;
            }

            foreach (var pair in saved)
            {
                _queries[pair.Key] = pair.Value;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the Last.fm cache.");
        }
    }

    private void Save()
    {
        var path = CacheFile();
        if (path is null)
        {
            return;
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(_queries, JsonOptions));
    }

    private static string? CacheFile()
    {
        var plugin = Plugin.Instance;
        return plugin is null ? null : Path.Combine(plugin.GetCacheDirectory(), "lastfm-cache.json");
    }
}
