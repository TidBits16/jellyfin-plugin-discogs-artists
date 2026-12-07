using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DiscogsArtists.Discogs;

/// <summary>
/// Saves Discogs lookups under Jellyfin's data folder so a later pass can skip them.
/// </summary>
public sealed class DiscogsDiskCache
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    private readonly ILogger _logger;
    private readonly object _sync = new();
    private readonly Dictionary<int, DiscogsRelease> _releases = [];
    private readonly Dictionary<int, DiscogsArtist> _artists = [];
    private readonly Dictionary<string, int> _releaseQueries = [];
    private readonly Dictionary<string, int> _artistQueries = [];
    private bool _loaded;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiscogsDiskCache"/> class.
    /// </summary>
    /// <param name="logger">Logger.</param>
    public DiscogsDiskCache(ILogger logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Reads a saved album match. Zero means Discogs had no usable release.
    /// </summary>
    /// <param name="key">Folded album and artist key.</param>
    /// <param name="release">The saved release, or null for a saved miss.</param>
    /// <returns>True when this album was looked up before.</returns>
    public bool TryGetReleaseQuery(string key, out DiscogsRelease? release)
    {
        lock (_sync)
        {
            Load();
            if (!_releaseQueries.TryGetValue(key, out var id))
            {
                release = null;
                return false;
            }

            if (id == 0 || !_releases.TryGetValue(id, out var found))
            {
                release = null;
                return id == 0;
            }

            release = found;
            return true;
        }
    }

    /// <summary>
    /// Stores an album match, including a miss.
    /// </summary>
    /// <param name="key">Folded album and artist key.</param>
    /// <param name="release">The chosen release, or null.</param>
    public void RememberReleaseQuery(string key, DiscogsRelease? release)
    {
        lock (_sync)
        {
            Load();
            if (release is { Id: > 0 })
            {
                _releases[release.Id] = release;
                _releaseQueries[key] = release.Id;
            }
            else
            {
                _releaseQueries[key] = 0;
            }

            Save();
        }
    }

    /// <summary>
    /// Reads a release saved by id.
    /// </summary>
    /// <param name="releaseId">Discogs release id.</param>
    /// <param name="release">The saved release.</param>
    /// <returns>True when the release is on disk.</returns>
    public bool TryGetRelease(int releaseId, out DiscogsRelease? release)
    {
        lock (_sync)
        {
            Load();
            if (_releases.TryGetValue(releaseId, out var found))
            {
                release = found;
                return true;
            }

            release = null;
            return false;
        }
    }

    /// <summary>
    /// Stores one release.
    /// </summary>
    /// <param name="release">Release returned by Discogs.</param>
    public void RememberRelease(DiscogsRelease release)
    {
        lock (_sync)
        {
            Load();
            if (release.Id <= 0)
            {
                return;
            }

            _releases[release.Id] = release;
            Save();
        }
    }

    /// <summary>
    /// Reads a saved artist match. Zero means Discogs had no usable artist.
    /// </summary>
    /// <param name="key">Folded artist name.</param>
    /// <param name="artist">The saved artist, or null for a saved miss.</param>
    /// <returns>True when this name was looked up before.</returns>
    public bool TryGetArtistQuery(string key, out DiscogsArtist? artist)
    {
        lock (_sync)
        {
            Load();
            if (!_artistQueries.TryGetValue(key, out var id))
            {
                artist = null;
                return false;
            }

            if (id == 0 || !_artists.TryGetValue(id, out var found))
            {
                artist = null;
                return id == 0;
            }

            artist = found;
            return true;
        }
    }

    /// <summary>
    /// Stores an artist match, including a miss.
    /// </summary>
    /// <param name="key">Folded artist name.</param>
    /// <param name="artist">The chosen artist, or null.</param>
    public void RememberArtistQuery(string key, DiscogsArtist? artist)
    {
        lock (_sync)
        {
            Load();
            if (artist is { Id: > 0 })
            {
                _artists[artist.Id] = artist;
                _artistQueries[key] = artist.Id;
            }
            else
            {
                _artistQueries[key] = 0;
            }

            Save();
        }
    }

    /// <summary>
    /// Reads an artist saved by id.
    /// </summary>
    /// <param name="artistId">Discogs artist id.</param>
    /// <param name="artist">The saved artist.</param>
    /// <returns>True when the artist is on disk.</returns>
    public bool TryGetArtist(int artistId, out DiscogsArtist? artist)
    {
        lock (_sync)
        {
            Load();
            if (_artists.TryGetValue(artistId, out var found))
            {
                artist = found;
                return true;
            }

            artist = null;
            return false;
        }
    }

    /// <summary>
    /// Stores one artist.
    /// </summary>
    /// <param name="artist">Artist returned by Discogs.</param>
    public void RememberArtist(DiscogsArtist artist)
    {
        lock (_sync)
        {
            Load();
            if (artist.Id <= 0)
            {
                return;
            }

            _artists[artist.Id] = artist;
            Save();
        }
    }

    /// <summary>
    /// Deletes the saved lookups.
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            _releases.Clear();
            _artists.Clear();
            _releaseQueries.Clear();
            _artistQueries.Clear();
            _loaded = true;
            var path = CacheFile();
            if (path is not null && File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private void Load()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        var path = CacheFile();
        if (path is null || !File.Exists(path))
        {
            return;
        }

        try
        {
            var document = JsonSerializer.Deserialize<DiscogsCacheDocument>(File.ReadAllText(path), JsonOptions);
            if (document is null)
            {
                return;
            }

            foreach (var pair in document.Releases)
            {
                _releases[pair.Key] = pair.Value;
            }

            foreach (var pair in document.Artists)
            {
                _artists[pair.Key] = pair.Value;
            }

            foreach (var pair in document.ReleaseQueries)
            {
                _releaseQueries[pair.Key] = pair.Value;
            }

            foreach (var pair in document.ArtistQueries)
            {
                _artistQueries[pair.Key] = pair.Value;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the Discogs cache. The next lookup will ask Discogs again.");
        }
    }

    private void Save()
    {
        var path = CacheFile();
        if (path is null)
        {
            return;
        }

        var document = new DiscogsCacheDocument
        {
            Releases = _releases,
            Artists = _artists,
            ReleaseQueries = _releaseQueries,
            ArtistQueries = _artistQueries
        };

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(document, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }

    private static string? CacheFile()
    {
        return Plugin.Instance?.GetDiscogsCacheFile();
    }

    private sealed class DiscogsCacheDocument
    {
        public Dictionary<int, DiscogsRelease> Releases { get; set; } = [];

        public Dictionary<int, DiscogsArtist> Artists { get; set; } = [];

        public Dictionary<string, int> ReleaseQueries { get; set; } = [];

        public Dictionary<string, int> ArtistQueries { get; set; } = [];
    }
}
