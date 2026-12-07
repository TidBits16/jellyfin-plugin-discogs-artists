using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.DiscogsArtists.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DiscogsArtists.MusicBrainz;

/// <summary>
/// Looks up a release on MusicBrainz and reads its artist credits.
/// </summary>
public sealed class MusicBrainzClient
{
    private const string UserAgent = "JellyfinGenres/1.0.16.0 (+https://jellyfin.org)";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly ILogger<MusicBrainzClient> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, IdentifiedRelease?> _queries = [];
    private DateTimeOffset _nextRequest = DateTimeOffset.MinValue;

    /// <summary>
    /// Initializes a new instance of the <see cref="MusicBrainzClient"/> class.
    /// </summary>
    /// <param name="logger">Logger.</param>
    public MusicBrainzClient(ILogger<MusicBrainzClient> logger)
    {
        _logger = logger;
        _http = new HttpClient
        {
            BaseAddress = new Uri("https://musicbrainz.org/"),
            Timeout = TimeSpan.FromSeconds(30)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        Load();
    }

    /// <summary>
    /// Finds the release that best matches an album.
    /// </summary>
    /// <param name="album">Album name.</param>
    /// <param name="currentArtists">Artists currently stored.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The release, or null when nothing was close enough.</returns>
    public async Task<IdentifiedRelease?> MatchAsync(string album, IReadOnlyList<string> currentArtists, CancellationToken cancellationToken)
    {
        var key = ArtistKey(album, currentArtists);
        lock (_queries)
        {
            if (_queries.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        var artist = currentArtists.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? string.Empty;
        var query = "release:\"" + album.Replace("\"", string.Empty, StringComparison.Ordinal) + "\"";
        if (!string.IsNullOrWhiteSpace(artist))
        {
            query += " AND artist:\"" + artist.Replace("\"", string.Empty, StringComparison.Ordinal) + "\"";
        }

        var search = await GetAsync<MbSearch>("ws/2/release/?query=" + Uri.EscapeDataString(query) + "&fmt=json&limit=5", cancellationToken).ConfigureAwait(false);
        IdentifiedRelease? best = null;
        var bestRank = 0;
        foreach (var hit in (search?.Releases ?? []).Take(3))
        {
            if (string.IsNullOrWhiteSpace(hit.Id))
            {
                continue;
            }

            var release = await GetReleaseAsync(hit.Id, cancellationToken).ConfigureAwait(false);
            if (release is null)
            {
                continue;
            }

            var rank = Discogs.ArtistCredits.MatchConfidence(album, release.Title, currentArtists, release.AlbumArtists) switch
            {
                "high" => 2,
                "medium" => 1,
                _ => 0
            };
            if (rank > bestRank)
            {
                bestRank = rank;
                best = release;
            }

            if (rank == 2)
            {
                break;
            }
        }

        lock (_queries)
        {
            _queries[key] = best;
            Save();
        }

        return best;
    }

    /// <summary>
    /// Loads one release by MusicBrainz id.
    /// </summary>
    /// <param name="id">Release id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The release, or null when MusicBrainz has no such id.</returns>
    public Task<IdentifiedRelease?> GetByIdAsync(string id, CancellationToken cancellationToken)
    {
        return GetReleaseAsync(id, cancellationToken);
    }

    /// <summary>
    /// Deletes saved MusicBrainz lookups.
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

    private async Task<IdentifiedRelease?> GetReleaseAsync(string id, CancellationToken cancellationToken)
    {
        var release = await GetAsync<MbRelease>(
            "ws/2/release/" + id + "?inc=artists+recordings&fmt=json",
            cancellationToken).ConfigureAwait(false);
        if (release is null || string.IsNullOrWhiteSpace(release.Id))
        {
            return null;
        }

        var tracks = new List<IdentifiedTrack>();
        foreach (var medium in release.Media)
        {
            foreach (var track in medium.Tracks)
            {
                var names = Names(track.Recording?.ArtistCredit);
                tracks.Add(new IdentifiedTrack(track.Title, names.Count > 0 ? names : Names(release.ArtistCredit)));
            }
        }

        return new IdentifiedRelease
        {
            Provider = "musicbrainz",
            Id = release.Id,
            Title = release.Title,
            AlbumArtists = Names(release.ArtistCredit),
            Tracks = tracks,
            Year = Discogs.ArtistCredits.Year(release.Date),
            Url = "https://musicbrainz.org/release/" + release.Id
        };
    }

    private async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var wait = _nextRequest - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }

            _nextRequest = DateTimeOffset.UtcNow.AddMilliseconds(1100);
        }
        finally
        {
            _gate.Release();
        }

        using var response = await _http.GetAsync(path, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogInformation("MusicBrainz returned HTTP {Status}", (int)response.StatusCode);
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    private static List<string> Names(IEnumerable<MbCredit>? credits)
    {
        var names = new List<string>();
        foreach (var credit in credits ?? [])
        {
            var name = string.IsNullOrWhiteSpace(credit.Name) ? credit.Artist?.Name : credit.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var trimmed = name.Trim();
            if (names.Any(existing => string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            names.Add(trimmed);
        }

        return names;
    }

    private static string ArtistKey(string album, IReadOnlyList<string> artists)
    {
        return Discogs.ArtistCredits.Fold(album) + "|" + string.Join('|', artists.Select(Discogs.ArtistCredits.Fold));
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
            _logger.LogWarning(ex, "Could not read the MusicBrainz cache.");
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
        return plugin is null ? null : Path.Combine(plugin.GetCacheDirectory(), "musicbrainz-cache.json");
    }

    private sealed class MbSearch
    {
        [JsonPropertyName("releases")]
        public List<MbRelease> Releases { get; set; } = [];
    }

    private sealed class MbRelease
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("date")]
        public string? Date { get; set; }

        [JsonPropertyName("artist-credit")]
        public List<MbCredit> ArtistCredit { get; set; } = [];

        [JsonPropertyName("media")]
        public List<MbMedium> Media { get; set; } = [];
    }

    private sealed class MbCredit
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("artist")]
        public MbArtist? Artist { get; set; }
    }

    private sealed class MbArtist
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private sealed class MbMedium
    {
        [JsonPropertyName("tracks")]
        public List<MbTrack> Tracks { get; set; } = [];
    }

    private sealed class MbTrack
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("recording")]
        public MbRecording? Recording { get; set; }
    }

    private sealed class MbRecording
    {
        [JsonPropertyName("artist-credit")]
        public List<MbCredit> ArtistCredit { get; set; } = [];
    }
}
