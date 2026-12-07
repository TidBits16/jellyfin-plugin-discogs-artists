using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DiscogsArtists.Discogs;

/// <summary>
/// Looks up album releases on Discogs. Requests stay under the authenticated rate limit.
/// </summary>
public sealed class DiscogsClient
{
    private const string UserAgent = "JellyfinDiscogsArtists/1.0.0 (+https://jellyfin.org)";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly ILogger<DiscogsClient> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<int, DiscogsRelease> _releases = [];
    private readonly Dictionary<int, DiscogsArtist> _artists = [];
    private readonly Dictionary<string, DiscogsRelease?> _queries = [];
    private readonly Dictionary<string, DiscogsArtist?> _artistQueries = [];
    private DateTimeOffset _nextRequest = DateTimeOffset.MinValue;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiscogsClient"/> class.
    /// </summary>
    /// <param name="logger">Logger.</param>
    public DiscogsClient(ILogger<DiscogsClient> logger)
    {
        _logger = logger;
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <summary>
    /// Finds the Discogs release that best matches an album and its current artist credit.
    /// </summary>
    /// <param name="album">Album name.</param>
    /// <param name="currentArtists">Artists currently stored in Jellyfin.</param>
    /// <param name="separators">Characters that split a combined credit.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The matching release, or null when nothing was close enough.</returns>
    public async Task<DiscogsRelease?> MatchReleaseAsync(
        string album,
        IReadOnlyList<string> currentArtists,
        string separators,
        CancellationToken cancellationToken)
    {
        var tokens = currentArtists
            .SelectMany(artist => ArtistCredits.Split(artist, separators))
            .Where(artist => !string.IsNullOrWhiteSpace(artist))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var cacheKey = ArtistCredits.Fold(album) + "|" + string.Join('|', tokens.Select(ArtistCredits.Fold));
        lock (_queries)
        {
            if (_queries.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }
        }

        var primary = tokens.FirstOrDefault() ?? string.Empty;
        var results = await SearchAsync(album, primary, cancellationToken).ConfigureAwait(false);
        if (results.Count == 0 && currentArtists.Count > 0 && !string.Equals(primary, currentArtists[0], StringComparison.Ordinal))
        {
            results = await SearchAsync(album, currentArtists[0], cancellationToken).ConfigureAwait(false);
        }

        DiscogsRelease? best = null;
        var bestRank = 0;
        var fetches = 0;
        foreach (var result in results
            .Select(result => (Result: result, Score: ArtistCredits.ScoreSearch(album, tokens, result.Title, result.Format)))
            .Where(candidate => candidate.Score >= 50)
            .OrderByDescending(candidate => candidate.Score)
            .Take(3))
        {
            fetches++;
            if (fetches > 2)
            {
                break;
            }

            var release = await GetReleaseAsync(result.Result.Id, cancellationToken).ConfigureAwait(false);
            if (release is null)
            {
                continue;
            }

            var proposed = ArtistCredits.Names(release.Artists);
            var confidence = ArtistCredits.Confidence(album, currentArtists, release, proposed);
            var rank = confidence switch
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
            _queries[cacheKey] = best;
        }

        if (best is null)
        {
            _logger.LogInformation("No Discogs release matched {Album}", album);
        }

        return best;
    }

    /// <summary>
    /// Gets one release by id.
    /// </summary>
    /// <param name="releaseId">Discogs release id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The release, or null when Discogs has no such id.</returns>
    public async Task<DiscogsRelease?> GetReleaseAsync(int releaseId, CancellationToken cancellationToken)
    {
        lock (_releases)
        {
            if (_releases.TryGetValue(releaseId, out var cached))
            {
                return cached;
            }
        }

        var release = await GetAsync<DiscogsRelease>(
            "/releases/" + releaseId.ToString(CultureInfo.InvariantCulture),
            null,
            cancellationToken).ConfigureAwait(false);

        if (release is null)
        {
            return null;
        }

        lock (_releases)
        {
            _releases[releaseId] = release;
        }

        return release;
    }

    /// <summary>
    /// Finds the Discogs artist whose name matches the library artist.
    /// </summary>
    /// <param name="name">Artist name in Jellyfin.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The artist, or null when Discogs has no close match.</returns>
    public async Task<DiscogsArtist?> MatchArtistAsync(string name, CancellationToken cancellationToken)
    {
        var cacheKey = ArtistCredits.Fold(ArtistCredits.CleanLabel(name));
        lock (_artistQueries)
        {
            if (_artistQueries.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }
        }

        var results = await SearchArtistsAsync(name, cancellationToken).ConfigureAwait(false);
        var wanted = ArtistCredits.Fold(ArtistCredits.CleanLabel(name));
        DiscogsArtist? best = null;
        var fetches = 0;
        foreach (var result in results.Take(5))
        {
            var title = ArtistCredits.Fold(ArtistCredits.CleanLabel(result.Title));
            if (title.Length == 0 || (title != wanted && !title.Contains(wanted, StringComparison.Ordinal) && !wanted.Contains(title, StringComparison.Ordinal)))
            {
                continue;
            }

            fetches++;
            if (fetches > 2)
            {
                break;
            }

            var artist = await GetArtistAsync(result.Id, cancellationToken).ConfigureAwait(false);
            if (artist is null)
            {
                continue;
            }

            var matched = ArtistCredits.Fold(ArtistCredits.CleanLabel(artist.Name));
            if (matched == wanted)
            {
                best = artist;
                break;
            }

            best ??= matched.Contains(wanted, StringComparison.Ordinal) || wanted.Contains(matched, StringComparison.Ordinal)
                ? artist
                : null;
        }

        lock (_artistQueries)
        {
            _artistQueries[cacheKey] = best;
        }

        return best;
    }

    /// <summary>
    /// Gets one artist by id.
    /// </summary>
    /// <param name="artistId">Discogs artist id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The artist, or null when Discogs has no such id.</returns>
    public async Task<DiscogsArtist?> GetArtistAsync(int artistId, CancellationToken cancellationToken)
    {
        lock (_artists)
        {
            if (_artists.TryGetValue(artistId, out var cached))
            {
                return cached;
            }
        }

        var artist = await GetAsync<DiscogsArtist>(
            "/artists/" + artistId.ToString(CultureInfo.InvariantCulture),
            null,
            cancellationToken).ConfigureAwait(false);
        if (artist is null)
        {
            return null;
        }

        lock (_artists)
        {
            _artists[artistId] = artist;
        }

        return artist;
    }

    /// <summary>
    /// Downloads an image with the Discogs user agent. The token is only sent to api.discogs.com.
    /// </summary>
    /// <param name="url">HTTPS image URL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The image, or null when the download failed.</returns>
    public async Task<DiscogsImageFile?> DownloadImageAsync(string url, CancellationToken cancellationToken)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        await WaitForRateLimitAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Equals("api.discogs.com", StringComparison.OrdinalIgnoreCase))
        {
            var token = Token();
            if (!string.IsNullOrWhiteSpace(token))
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Discogs token=" + token);
            }
        }

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogInformation("Discogs image download returned HTTP {Status}", (int)response.StatusCode);
            return null;
        }

        var mime = response.Content.Headers.ContentType?.MediaType;
        if (string.IsNullOrWhiteSpace(mime) || !mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            mime = "image/jpeg";
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return bytes.Length == 0 ? null : new DiscogsImageFile(bytes, mime);
    }

    private async Task<IReadOnlyList<DiscogsSearchResult>> SearchArtistsAsync(string name, CancellationToken cancellationToken)
    {
        var response = await GetAsync<DiscogsSearchResponse>(
            "/database/search",
            [
                new("type", "artist"),
                new("q", name),
                new("per_page", "5")
            ],
            cancellationToken).ConfigureAwait(false);
        return response?.Results ?? [];
    }

    private async Task<IReadOnlyList<DiscogsSearchResult>> SearchAsync(string album, string artist, CancellationToken cancellationToken)
    {
        var query = new List<KeyValuePair<string, string>>
        {
            new("type", "release"),
            new("release_title", album),
            new("per_page", "8")
        };

        if (!string.IsNullOrWhiteSpace(artist))
        {
            query.Add(new KeyValuePair<string, string>("artist", artist));
        }

        var response = await GetAsync<DiscogsSearchResponse>("/database/search", query, cancellationToken).ConfigureAwait(false);
        return response?.Results ?? [];
    }

    private async Task<T?> GetAsync<T>(string path, List<KeyValuePair<string, string>>? query, CancellationToken cancellationToken)
        where T : class
    {
        var token = Token();
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("Add a Discogs personal access token in the plugin settings.");
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            await WaitForRateLimitAsync(cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, BuildUrl(path, query));
            request.Headers.TryAddWithoutValidation("Authorization", "Discogs token=" + token);

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt == 0)
            {
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5);
                _logger.LogInformation("Discogs rate limit hit. Waiting {DelaySeconds} seconds.", delay.TotalSeconds);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                throw new InvalidOperationException("Discogs rejected the personal access token.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException("Discogs returned HTTP " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) + ".");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("Discogs rate limit did not clear.");
    }

    private async Task WaitForRateLimitAsync(CancellationToken cancellationToken)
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
    }

    private static string Token()
    {
        return Plugin.Instance?.Configuration.DiscogsToken.Trim() ?? string.Empty;
    }

    private static string BuildUrl(string path, IReadOnlyList<KeyValuePair<string, string>>? query)
    {
        var root = "https://api.discogs.com" + path;
        if (query is null || query.Count == 0)
        {
            return root;
        }

        var encoded = string.Join(
            '&',
            query.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        return root + "?" + encoded;
    }
}
