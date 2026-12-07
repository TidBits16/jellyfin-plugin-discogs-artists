using System.Globalization;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.DiscogsArtists.Configuration;
using Jellyfin.Plugin.DiscogsArtists.Discogs;
using Jellyfin.Plugin.DiscogsArtists.LastFm;
using Jellyfin.Plugin.DiscogsArtists.MusicBrainz;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DiscogsArtists.Library;

/// <summary>
/// Previews and applies Discogs artist credits for the music library.
/// </summary>
public sealed class ArtistLibraryService
{
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly DiscogsClient _discogs;
    private readonly MusicBrainzClient _musicBrainz;
    private readonly LastFmClient _lastFm;
    private readonly ILogger<ArtistLibraryService> _logger;
    private readonly object _sync = new();
    private readonly List<ArtistPreviewRow> _results = [];
    private CancellationTokenSource? _cancel;
    private bool _running;
    private string _mode = "idle";
    private string _target = "music";
    private string _current = "Idle.";
    private int _completed;
    private int _total;
    private string? _error;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArtistLibraryService"/> class.
    /// </summary>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="providerManager">Provider manager, used to store downloaded images.</param>
    /// <param name="discogs">Discogs client.</param>
    /// <param name="musicBrainz">MusicBrainz client.</param>
    /// <param name="lastFm">Last.fm client.</param>
    /// <param name="logger">Logger.</param>
    public ArtistLibraryService(ILibraryManager libraryManager, IProviderManager providerManager, DiscogsClient discogs, MusicBrainzClient musicBrainz, LastFmClient lastFm, ILogger<ArtistLibraryService> logger)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _discogs = discogs;
        _musicBrainz = musicBrainz;
        _lastFm = lastFm;
        _logger = logger;
    }

    /// <summary>
    /// Copies the current pass so the settings page can render it.
    /// </summary>
    /// <returns>The current preview state.</returns>
    public PreviewState GetState()
    {
        lock (_sync)
        {
            return CopyState();
        }
    }

    /// <summary>
    /// Starts a library preview. Does nothing when a pass is already running.
    /// </summary>
    /// <returns>True when the preview started.</returns>
    public bool TryStartPreview()
    {
        lock (_sync)
        {
            if (_running)
            {
                return false;
            }

            Begin("preview", "music");
        }

        _ = Task.Run(() => RunPreviewAsync(_cancel!.Token));
        return true;
    }

    /// <summary>
    /// Starts an artist preview. Does nothing when a pass is already running.
    /// </summary>
    /// <returns>True when the preview started.</returns>
    public bool TryStartArtistPreview()
    {
        lock (_sync)
        {
            if (_running)
            {
                return false;
            }

            Begin("preview", "artists");
        }

        _ = Task.Run(() => RunArtistPreviewAsync(_cancel!.Token));
        return true;
    }

    /// <summary>
    /// Starts an apply pass for albums the settings page selected.
    /// </summary>
    /// <param name="itemIds">Album ids to update.</param>
    /// <returns>True when the pass started.</returns>
    public bool TryStartApply(IReadOnlyCollection<Guid> itemIds)
    {
        List<ArtistPreviewRow> selected;
        lock (_sync)
        {
            if (_running)
            {
                return false;
            }

            selected = _results
                .Where(row => row.Kind == "track" && row.ItemId is Guid id && itemIds.Contains(id) && row.Changed && row.Confidence != "none")
                .ToList();
            if (selected.Count == 0)
            {
                _current = "Nothing selected to apply.";
                _error = null;
                return true;
            }

            Begin("apply", "music");
            _total = selected.Count;
            _current = "Updating tracks…";
        }

        _ = Task.Run(() => RunApplyAsync(selected, _cancel!.Token));
        return true;
    }

    /// <summary>
    /// Starts an apply pass for artists the settings page selected.
    /// </summary>
    /// <param name="itemIds">Artist ids to update.</param>
    /// <returns>True when the pass started.</returns>
    public bool TryStartArtistApply(IReadOnlyCollection<Guid> itemIds)
    {
        List<ArtistPreviewRow> selected;
        lock (_sync)
        {
            if (_running)
            {
                return false;
            }

            selected = _results
                .Where(row => row.Kind == "artist" && row.ItemId is Guid id && itemIds.Contains(id) && row.Changed && row.Confidence != "none")
                .ToList();
            if (selected.Count == 0)
            {
                _target = "artists";
                _current = "Nothing selected needs a photo or biography.";
                _error = null;
                return true;
            }

            Begin("apply", "artists");
            _total = selected.Count;
            _current = "Updating artists…";
        }

        _ = Task.Run(() => RunApplyAsync(selected, _cancel!.Token));
        return true;
    }

    /// <summary>
    /// Asks the running pass to stop.
    /// </summary>
    /// <returns>True when a pass was running.</returns>
    public bool TryCancel()
    {
        lock (_sync)
        {
            if (!_running || _cancel is null)
            {
                return false;
            }

            _cancel.Cancel();
            _current = "Stopping…";
            return true;
        }
    }

    /// <summary>
    /// Looks up one album by name and adds it to the preview list.
    /// </summary>
    /// <param name="album">Album name.</param>
    /// <param name="artist">Artist credit, which may still be combined.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The preview row.</returns>
    public async Task<ArtistPreviewRow> LookupAsync(string album, string artist, CancellationToken cancellationToken)
    {
        var artists = string.IsNullOrWhiteSpace(artist) ? [] : new List<string> { artist.Trim() };
        lock (_sync)
        {
            if (!_running)
            {
                _target = "music";
                _current = "Looking up “" + album.Trim() + "” on Discogs…";
                _error = null;
            }
        }

        var row = await MatchAsync(album.Trim(), artists, null, cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            if (!_running)
            {
                _results.Insert(0, row);
                _current = row.Note;
            }
        }

        return row;
    }

    /// <summary>
    /// Looks up one artist by name and adds the row to the preview list.
    /// </summary>
    /// <param name="name">Artist name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The preview row.</returns>
    public async Task<ArtistPreviewRow> LookupArtistAsync(string name, CancellationToken cancellationToken)
    {
        var trimmed = name.Trim();
        lock (_sync)
        {
            if (!_running)
            {
                _target = "artists";
                _current = "Looking up artist “" + trimmed + "” on Discogs…";
                _error = null;
            }
        }

        var row = await MatchArtistAsync(trimmed, null, false, string.Empty, cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            if (!_running)
            {
                _results.Insert(0, row);
                _current = row.Note;
            }
        }

        return row;
    }

    private async Task RunPreviewAsync(CancellationToken cancellationToken)
    {
        try
        {
            var config = Configuration();
            if (MetadataProviders.Enabled(config).Count == 0)
            {
                lock (_sync)
                {
                    _current = "Check a provider to look up tracks.";
                }

                return;
            }

            var albums = AlbumsToPreview().ToList();
            lock (_sync)
            {
                _total = albums.Count;
                _current = albums.Count == 0
                    ? "No tracks to look up."
                    : "Looking up tracks…";
            }

            var workers = Math.Clamp(config.Workers, 1, 4);
            await Parallel.ForEachAsync(
                albums,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = workers,
                    CancellationToken = cancellationToken
                },
                async (album, token) =>
                {
                    var currentArtists = CurrentArtists(album);
                    lock (_sync)
                    {
                        _current = "Looking up tracks on “" + album.Name + "”…";
                    }

                    List<ArtistPreviewRow> rows;
                    try
                    {
                        rows = await MatchTracksAsync(album, currentArtists, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Discogs lookup failed for {Album}", album.Name);
                        rows =
                        [
                            new ArtistPreviewRow
                            {
                                Kind = "track",
                                Album = album.Name,
                                Title = album.Name,
                                CurrentArtists = currentArtists.ToList(),
                                Confidence = "none",
                                Note = ex.Message
                            }
                        ];
                    }

                    lock (_sync)
                    {
                        _results.AddRange(rows);
                        _completed++;
                    }
                }).ConfigureAwait(false);

            lock (_sync)
            {
                var changes = _results.Count(row => row.Changed && row.ItemId is not null);
                if (_total == 0)
                {
                    _current = "No tracks to look up.";
                }
                else if (changes == 0)
                {
                    _current = "Finished. No track updates.";
                }
                else
                {
                    _current = "Finished. " + changes.ToString(CultureInfo.InvariantCulture) + " track updates. Choose which ones to apply.";
                }
            }
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                _current = "Stopped.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Discogs preview failed");
            lock (_sync)
            {
                _error = ex.Message;
                _current = ex.Message;
            }
        }
        finally
        {
            Finish();
        }
    }

    private async Task RunApplyAsync(IReadOnlyList<ArtistPreviewRow> rows, CancellationToken cancellationToken)
    {
        try
        {
            var updated = 0;
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var label = string.IsNullOrWhiteSpace(row.Title) ? row.Album : row.Title;
                lock (_sync)
                {
                    _current = row.Kind == "artist"
                        ? "Updating artist “" + label + "”…"
                        : "Updating “" + label + "”: " + string.Join(", ", row.CurrentArtists) + " → " + string.Join(", ", row.ProposedArtists);
                }

                var applied = false;
                string? failure = null;
                try
                {
                    applied = row.Kind switch
                    {
                        "artist" => await ApplyArtistRowAsync(row, cancellationToken).ConfigureAwait(false),
                        "track" => await ApplyTrackAsync(row, cancellationToken).ConfigureAwait(false),
                        _ => await ApplyRowAsync(row, cancellationToken).ConfigureAwait(false)
                    };
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not update artists for {Album}", row.Album);
                    failure = ex.Message;
                }

                lock (_sync)
                {
                    if (applied)
                    {
                        updated++;
                        row.Changed = false;
                        row.CurrentArtists = row.ProposedArtists.ToList();
                        row.Note = "Updated. " + row.Note;
                    }
                    else if (failure is not null)
                    {
                        row.Note = failure;
                    }

                    _completed++;
                }
            }

            lock (_sync)
            {
                var artistPass = rows.Count > 0 && rows.All(row => row.Kind == "artist");
                var trackPass = rows.Count > 0 && rows.All(row => row.Kind == "track");
                _current = artistPass
                    ? "Updated " + updated.ToString(CultureInfo.InvariantCulture) + " artists."
                    : trackPass
                        ? "Updated " + updated.ToString(CultureInfo.InvariantCulture) + " tracks."
                        : "Updated artist credits on " + updated.ToString(CultureInfo.InvariantCulture) + " albums.";
            }
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                _current = "Stopped.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Discogs apply failed");
            lock (_sync)
            {
                _error = ex.Message;
                _current = ex.Message;
            }
        }
        finally
        {
            Finish();
        }
    }

    private async Task<bool> ApplyRowAsync(ArtistPreviewRow row, CancellationToken cancellationToken)
    {
        if (row.ItemId is not Guid id || row.ProposedArtists.Count == 0)
        {
            return false;
        }

        if (_libraryManager.GetItemById(id) is not MusicAlbum album)
        {
            row.Note = "Album is no longer in the library.";
            return false;
        }

        var separators = ArtistCredits.CombinedSeparators;
        DiscogsRelease? release = null;
        if (row.DiscogsReleaseId is int releaseId)
        {
            release = await _discogs.GetReleaseAsync(releaseId, cancellationToken).ConfigureAwait(false);
        }

        var albumArtists = row.ProposedArtists;
        var tracks = album.Tracks.ToList();
        foreach (var track in tracks)
        {
            var trackReplacement = TrackArtists(track, release, albumArtists);
            var nextAlbumArtists = ArtistCredits.ExpandCombined(track.AlbumArtists, albumArtists, separators);
            var nextArtists = ArtistCredits.ExpandCombined(track.Artists, trackReplacement, separators);
            if (ArtistCredits.SameArtists(track.AlbumArtists, nextAlbumArtists)
                && ArtistCredits.SameArtists(track.Artists, nextArtists))
            {
                continue;
            }

            track.AlbumArtists = nextAlbumArtists.ToArray();
            track.Artists = nextArtists.ToArray();
            StampRelease(track, release);
            await SavePeopleAsync(track, track.AlbumArtists, track.Artists, cancellationToken).ConfigureAwait(false);
        }

        var nextAlbumCredits = ArtistCredits.ExpandCombined(album.AlbumArtists, albumArtists, separators);
        var contributing = tracks
            .SelectMany(track => track.Artists)
            .Concat(nextAlbumCredits)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        album.AlbumArtists = nextAlbumCredits.ToArray();
        album.Artists = contributing;
        StampRelease(album, release);
        await SavePeopleAsync(album, album.AlbumArtists, album.Artists, cancellationToken).ConfigureAwait(false);

        foreach (var name in contributing)
        {
            _libraryManager.GetArtist(name);
        }

        await TrySavePrimaryImageAsync(album, row.ImageUrl, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Updated {Album} artists to {Artists}", album.Name, string.Join(", ", nextAlbumCredits));
        return true;
    }

    private async Task<bool> ApplyTrackAsync(ArtistPreviewRow row, CancellationToken cancellationToken)
    {
        if (row.ItemId is not Guid id)
        {
            return false;
        }

        if (_libraryManager.GetItemById(id) is not Audio track)
        {
            row.Note = "Track is no longer in the library.";
            return false;
        }

        var parent = track.GetParent() as MusicAlbum;
        var identified = await ReloadReleaseAsync(row, cancellationToken).ConfigureAwait(false);
        if (identified is null)
        {
            row.Note = "That release is no longer available.";
            return false;
        }

        var nextAlbumArtists = identified.AlbumArtists;
        var nextArtists = ArtistsForTrack(track, identified);
        if (nextAlbumArtists.Count == 0 || nextArtists.Count == 0)
        {
            return false;
        }

        if (ArtistCredits.SameArtists(track.AlbumArtists, nextAlbumArtists)
            && ArtistCredits.SameArtists(track.Artists, nextArtists))
        {
            row.Changed = false;
            row.Note = "Already updated.";
            return false;
        }

        track.AlbumArtists = nextAlbumArtists.ToArray();
        track.Artists = nextArtists.ToArray();
        StampIdentified(track, identified);
        await SavePeopleAsync(track, track.AlbumArtists, track.Artists, cancellationToken).ConfigureAwait(false);
        foreach (var name in nextAlbumArtists.Concat(nextArtists))
        {
            _libraryManager.GetArtist(name);
        }

        if (parent is not null)
        {
            await SyncAlbumAsync(parent, cancellationToken).ConfigureAwait(false);
        }

        _logger.LogInformation("Updated {Track} artists to {Artists}", track.Name, string.Join(", ", nextArtists));
        return true;
    }

    private async Task SyncAlbumAsync(MusicAlbum album, CancellationToken cancellationToken)
    {
        var tracks = album.Tracks.ToList();
        var albumArtists = tracks
            .SelectMany(track => track.AlbumArtists)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var artists = tracks
            .SelectMany(track => track.Artists)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (albumArtists.Length == 0 && artists.Length == 0)
        {
            return;
        }

        if (ArtistCredits.SameArtists(album.AlbumArtists, albumArtists)
            && ArtistCredits.SameArtists(album.Artists, artists))
        {
            return;
        }

        if (albumArtists.Length > 0)
        {
            album.AlbumArtists = albumArtists;
        }

        if (artists.Length > 0)
        {
            album.Artists = artists;
        }

        await SavePeopleAsync(album, album.AlbumArtists, album.Artists, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<ArtistPreviewRow>> MatchTracksAsync(
        MusicAlbum album,
        IReadOnlyList<string> currentArtists,
        CancellationToken cancellationToken)
    {
        IdentifiedRelease? release = null;
        var confidence = "none";
        foreach (var provider in MetadataProviders.Enabled(Configuration()))
        {
            var candidate = await IdentifyAsync(provider, album.Name, currentArtists, cancellationToken).ConfigureAwait(false);
            if (candidate is null || candidate.AlbumArtists.Count == 0)
            {
                continue;
            }

            var rank = ArtistCredits.MatchConfidence(album.Name, candidate.Title, currentArtists, candidate.AlbumArtists);
            if (rank is not ("high" or "medium"))
            {
                continue;
            }

            release = candidate;
            confidence = rank;
            break;
        }

        if (release is null)
        {
            return [];
        }

        var albumArtists = release.AlbumArtists;
        var rows = new List<ArtistPreviewRow>();
        foreach (var track in album.Tracks.OrderBy(song => song.IndexNumber ?? 0).ThenBy(song => song.Name, StringComparer.OrdinalIgnoreCase))
        {
            var trackArtists = ArtistsForTrack(track, release);
            if (trackArtists.Count == 0
                || (ArtistCredits.SameArtists(track.Artists, trackArtists)
                    && ArtistCredits.SameArtists(track.AlbumArtists, albumArtists)))
            {
                continue;
            }

            var showingArtists = !ArtistCredits.SameArtists(track.Artists, trackArtists) || track.Artists.Count == 0;
            var current = (showingArtists ? track.Artists : track.AlbumArtists)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToList();
            var proposed = (showingArtists ? trackArtists : albumArtists)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToList();
            if (proposed.Count == 0 || ArtistCredits.SameArtists(current, proposed))
            {
                continue;
            }

            rows.Add(new ArtistPreviewRow
            {
                Kind = "track",
                ItemId = track.Id,
                Title = track.Name,
                Album = album.Name,
                CurrentArtists = current,
                ProposedArtists = proposed,
                Year = release.Year,
                DiscogsUrl = release.Url,
                Provider = release.Provider,
                ProviderReleaseId = release.Id,
                DiscogsReleaseId = release.Provider == "discogs" && int.TryParse(release.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var discogsId) ? discogsId : null,
                Confidence = confidence,
                Changed = true,
                Note = release.Provider + " credits " + string.Join(", ", proposed) + "."
            });
        }

        return rows;
    }

    private async Task<IdentifiedRelease?> IdentifyAsync(
        string provider,
        string album,
        IReadOnlyList<string> currentArtists,
        CancellationToken cancellationToken)
    {
        if (provider == "discogs")
        {
            var release = await _discogs.MatchReleaseAsync(album, currentArtists, ArtistCredits.CombinedSeparators, cancellationToken).ConfigureAwait(false);
            return release is null ? null : FromDiscogs(release);
        }

        if (provider == "musicbrainz")
        {
            return await _musicBrainz.MatchAsync(album, currentArtists, cancellationToken).ConfigureAwait(false);
        }

        if (provider == "lastfm")
        {
            return await _lastFm.MatchAsync(album, currentArtists, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private async Task<IdentifiedRelease?> ReloadReleaseAsync(ArtistPreviewRow row, CancellationToken cancellationToken)
    {
        if (row.Provider == "musicbrainz" && !string.IsNullOrWhiteSpace(row.ProviderReleaseId))
        {
            return await _musicBrainz.GetByIdAsync(row.ProviderReleaseId, cancellationToken).ConfigureAwait(false);
        }

        if (row.Provider == "lastfm")
        {
            return await _lastFm.MatchAsync(row.Album, row.CurrentArtists, cancellationToken).ConfigureAwait(false);
        }

        var releaseId = row.DiscogsReleaseId
            ?? (int.TryParse(row.ProviderReleaseId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : (int?)null);
        if (releaseId is not int id)
        {
            return null;
        }

        var release = await _discogs.GetReleaseAsync(id, cancellationToken).ConfigureAwait(false);
        return release is null ? null : FromDiscogs(release);
    }

    private static IdentifiedRelease FromDiscogs(DiscogsRelease release)
    {
        return new IdentifiedRelease
        {
            Provider = "discogs",
            Id = release.Id.ToString(CultureInfo.InvariantCulture),
            Title = release.Title,
            AlbumArtists = ArtistCredits.Names(release.Artists),
            Tracks = release.Tracklist
                .Select(track => new IdentifiedTrack(track.Title, ArtistCredits.Names(track.Artists)))
                .ToList(),
            Year = ArtistCredits.Year(release.Released),
            Url = "https://www.discogs.com/release/" + release.Id.ToString(CultureInfo.InvariantCulture)
        };
    }

    private static IReadOnlyList<string> ArtistsForTrack(Audio track, IdentifiedRelease release)
    {
        var folded = ArtistCredits.Fold(track.Name);
        var match = release.Tracks.FirstOrDefault(song =>
            ArtistCredits.Fold(song.Title) == folded && song.Artists.Count > 0);
        return match?.Artists is { Count: > 0 } artists ? artists : release.AlbumArtists;
    }

    private static void StampIdentified(BaseItem item, IdentifiedRelease release)
    {
        if (release.Provider == "musicbrainz")
        {
            item.ProviderIds["MusicBrainzRelease"] = release.Id;
            return;
        }

        item.ProviderIds["DiscogsRelease"] = release.Id;
    }

    private async Task RunArtistPreviewAsync(CancellationToken cancellationToken)
    {
        try
        {
            var artists = ArtistsToPreview().ToList();
            lock (_sync)
            {
                _total = artists.Count;
                _current = artists.Count == 0
                    ? "No artists to look up."
                    : "Starting Discogs artist lookup…";
            }

            foreach (var artist in artists)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (_sync)
                {
                    _current = "Looking up artist “" + artist.Name + "” on Discogs…";
                }

                ArtistPreviewRow row;
                try
                {
                    row = await MatchArtistAsync(
                        artist.Name,
                        artist.Id,
                        artist.HasImage(ImageType.Primary),
                        artist.Overview,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Discogs lookup failed for artist {Artist}", artist.Name);
                    row = new ArtistPreviewRow
                    {
                        Kind = "artist",
                        ItemId = artist.Id,
                        Title = artist.Name,
                        Album = artist.Name,
                        Confidence = "none",
                        Note = ex.Message
                    };
                }

                lock (_sync)
                {
                    _results.Add(row);
                    _completed++;
                }
            }

            lock (_sync)
            {
                var changes = _results.Count(row => row.Changed);
                _current = _results.Count == 0
                    ? "No artists to look up."
                    : "Finished. " + changes.ToString(CultureInfo.InvariantCulture) + " of " + _results.Count.ToString(CultureInfo.InvariantCulture) + " artists have a photo or biography to add.";
            }
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                _current = "Stopped.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Discogs artist preview failed");
            lock (_sync)
            {
                _error = ex.Message;
                _current = ex.Message;
            }
        }
        finally
        {
            Finish();
        }
    }

    private async Task<bool> ApplyArtistRowAsync(ArtistPreviewRow row, CancellationToken cancellationToken)
    {
        if (row.ItemId is not Guid id)
        {
            return false;
        }

        if (_libraryManager.GetItemById(id) is not MusicArtist artist)
        {
            row.Note = "Artist is no longer in the library.";
            return false;
        }

        var savedImage = await TrySavePrimaryImageAsync(artist, row.ImageUrl, cancellationToken).ConfigureAwait(false);
        var savedOverview = false;
        if (string.IsNullOrWhiteSpace(artist.Overview) && !string.IsNullOrWhiteSpace(row.Profile))
        {
            artist.Overview = row.Profile;
            if (row.DiscogsArtistId is int artistId)
            {
                artist.ProviderIds["Discogs"] = artistId.ToString(CultureInfo.InvariantCulture);
            }

            var parent = artist.GetParent() ?? artist;
            await _libraryManager.UpdateItemAsync(artist, parent, ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
            savedOverview = true;
        }
        else if (savedImage && row.DiscogsArtistId is int imageArtistId)
        {
            artist.ProviderIds["Discogs"] = imageArtistId.ToString(CultureInfo.InvariantCulture);
            var parent = artist.GetParent() ?? artist;
            await _libraryManager.UpdateItemAsync(artist, parent, ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
        }

        if (!savedImage && !savedOverview)
        {
            row.Note = "Nothing to add. The photo and biography are already set.";
            return false;
        }

        _logger.LogInformation("Updated artist {Artist} from Discogs", artist.Name);
        return true;
    }

    private async Task<ArtistPreviewRow> MatchArtistAsync(
        string name,
        Guid? itemId,
        bool hasImage,
        string? overview,
        CancellationToken cancellationToken)
    {
        var row = new ArtistPreviewRow
        {
            Kind = "artist",
            ItemId = itemId,
            Title = name,
            Album = name,
            HasImage = hasImage,
            CurrentArtists = string.IsNullOrWhiteSpace(name) ? [] : [name]
        };

        if (string.IsNullOrWhiteSpace(name))
        {
            row.Note = "Artist name is required.";
            return row;
        }

        if (ArtistCredits.IsCombined(name, ArtistCredits.CombinedSeparators))
        {
            row.Note = "This name still joins more than one artist. Run the music action to split it.";
            return row;
        }

        var match = await _discogs.MatchArtistAsync(name, cancellationToken).ConfigureAwait(false);
        if (match is null)
        {
            row.Note = "No Discogs artist matched.";
            return row;
        }

        var matchedName = ArtistCredits.CleanLabel(match.Name);
        var wanted = ArtistCredits.Fold(ArtistCredits.CleanLabel(name));
        var folded = ArtistCredits.Fold(matchedName);
        row.Confidence = folded == wanted ? "high" : "medium";
        row.ProposedArtists = string.IsNullOrWhiteSpace(matchedName) ? [] : [matchedName];
        row.DiscogsArtistId = match.Id;
        row.DiscogsUrl = "https://www.discogs.com/artist/" + match.Id.ToString(CultureInfo.InvariantCulture);
        row.Profile = ArtistCredits.CleanProfile(match.Profile);
        var images = DiscogsImages.Pick(match.Images, null);
        row.ImageUrl = images.Full;
        row.CoverUrl = images.Thumb;

        var needsImage = !hasImage && row.ImageUrl is not null;
        var needsOverview = string.IsNullOrWhiteSpace(overview) && !string.IsNullOrWhiteSpace(row.Profile);
        row.Changed = row.Confidence != "none" && (needsImage || needsOverview);
        if (needsImage && needsOverview)
        {
            row.Note = "Discogs has a photo and a biography.";
        }
        else if (needsImage)
        {
            row.Note = "Discogs has a photo.";
        }
        else if (needsOverview)
        {
            row.Note = "Discogs has a biography.";
        }
        else if (row.ImageUrl is null)
        {
            row.Note = "Discogs has this artist, and no photo to add.";
        }
        else
        {
            row.Note = "Jellyfin already has a photo and a biography.";
        }

        return row;
    }

    private async Task<ArtistPreviewRow> MatchAsync(
        string albumName,
        IReadOnlyList<string> currentArtists,
        Guid? itemId,
        CancellationToken cancellationToken)
    {
        var hasImage = itemId is Guid albumId
            && _libraryManager.GetItemById(albumId) is BaseItem albumItem
            && albumItem.HasImage(ImageType.Primary);
        var row = new ArtistPreviewRow
        {
            Kind = "music",
            ItemId = itemId,
            Title = albumName,
            Album = albumName,
            HasImage = hasImage,
            CurrentArtists = currentArtists.ToList()
        };

        if (string.IsNullOrWhiteSpace(albumName))
        {
            row.Note = "Album name is required.";
            return row;
        }

        var separators = ArtistCredits.CombinedSeparators;
        var release = await _discogs.MatchReleaseAsync(albumName, currentArtists, separators, cancellationToken).ConfigureAwait(false);
        if (release is null)
        {
            var local = currentArtists.SelectMany(artist => ArtistCredits.Split(artist, separators)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            row.ProposedArtists = local;
            row.Confidence = local.Count > currentArtists.Count ? "local" : "none";
            row.Changed = row.Confidence == "local" && !ArtistCredits.SameArtists(currentArtists, local);
            row.Note = row.Changed
                ? "No Discogs release matched. This split is only the separator, not a Discogs credit."
                : "No Discogs release matched.";
            return row;
        }

        var proposed = ArtistCredits.Names(release.Artists);
        row.ProposedArtists = proposed.ToList();
        row.DiscogsReleaseId = release.Id;
        row.Year = ArtistCredits.Year(release.Released);
        row.Genres = release.Genres.Concat(release.Styles).Where(genre => !string.IsNullOrWhiteSpace(genre)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        row.DiscogsUrl = "https://www.discogs.com/release/" + release.Id.ToString(CultureInfo.InvariantCulture);
        var images = DiscogsImages.Pick(release.Images, release.Thumb);
        row.ImageUrl = images.Full;
        row.CoverUrl = images.Thumb ?? release.Thumb;
        row.Confidence = ArtistCredits.Confidence(albumName, currentArtists, release, proposed);
        var creditsChanged = row.Confidence != "none" && !ArtistCredits.SameArtists(currentArtists, proposed);
        var needsCover = !hasImage && row.ImageUrl is not null && row.Confidence is "high" or "medium";
        row.Changed = creditsChanged || needsCover;

        if (proposed.Count == 1 && ArtistCredits.IsCombined(proposed[0], separators))
        {
            row.Changed = false;
            row.Note = "Discogs keeps “" + proposed[0] + "” as one artist.";
            return row;
        }

        if (creditsChanged && needsCover)
        {
            row.Note = "Discogs credits " + string.Join(", ", proposed) + ", and has cover art.";
        }
        else if (creditsChanged)
        {
            row.Note = "Discogs credits " + string.Join(", ", proposed) + ".";
        }
        else if (needsCover)
        {
            row.Note = "Discogs has cover art for this album.";
        }
        else
        {
            row.Note = "Already matches the Discogs credit.";
        }

        return row;
    }

    private IEnumerable<MusicAlbum> AlbumsToPreview()
    {
        return _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.MusicAlbum],
            Recursive = true
        }).OfType<MusicAlbum>()
            .Where(album => !string.IsNullOrWhiteSpace(album.Name))
            .OrderBy(album => album.Name, StringComparer.OrdinalIgnoreCase);
    }

    private IEnumerable<MusicArtist> ArtistsToPreview()
    {
        return _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.MusicArtist],
            Recursive = true
        }).OfType<MusicArtist>()
            .Where(artist => !string.IsNullOrWhiteSpace(artist.Name))
            .OrderBy(artist => artist.HasImage(ImageType.Primary))
            .ThenBy(artist => !string.IsNullOrWhiteSpace(artist.Overview))
            .ThenBy(artist => artist.Name, StringComparer.OrdinalIgnoreCase);
    }

    private static List<string> CurrentArtists(MusicAlbum album)
    {
        if (album.AlbumArtists.Count > 0)
        {
            return album.AlbumArtists.Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
        }

        var fromTracks = album.Tracks
            .SelectMany(track => track.AlbumArtists)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (fromTracks.Count > 0)
        {
            return fromTracks;
        }

        return album.Artists.Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
    }

    private static IReadOnlyList<string> TrackArtists(Audio track, DiscogsRelease? release, IReadOnlyList<string> albumArtists)
    {
        if (release is null)
        {
            return albumArtists;
        }

        var folded = ArtistCredits.Fold(track.Name);
        var match = release.Tracklist.FirstOrDefault(song =>
            !string.Equals(song.Type, "heading", StringComparison.OrdinalIgnoreCase)
            && ArtistCredits.Fold(song.Title) == folded
            && song.Artists is { Count: > 0 });

        return match?.Artists is { Count: > 0 } artists
            ? ArtistCredits.Names(artists)
            : albumArtists;
    }

    private async Task SavePeopleAsync(
        BaseItem item,
        IReadOnlyList<string> albumArtists,
        IReadOnlyList<string> artists,
        CancellationToken cancellationToken)
    {
        var people = _libraryManager.GetPeople(item)
            .Where(person => person.Type is not PersonKind.AlbumArtist and not PersonKind.Artist)
            .Select(person => new PersonInfo
            {
                Name = person.Name,
                Type = person.Type,
                Role = person.Role,
                SortOrder = person.SortOrder
            })
            .ToList();

        AddArtists(people, albumArtists, PersonKind.AlbumArtist);
        AddArtists(people, artists, PersonKind.Artist);
        if (people.Count == 0)
        {
            return;
        }

        var parent = item.GetParent() ?? item;
        await _libraryManager.UpdateItemAsync(item, parent, ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
        await _libraryManager.UpdatePeopleAsync(item, people, cancellationToken).ConfigureAwait(false);
    }

    private static void AddArtists(List<PersonInfo> people, IReadOnlyList<string> names, PersonKind type)
    {
        var order = 0;
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var trimmed = name.Trim();
            if (people.Any(person => person.Type == type && string.Equals(person.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            people.Add(new PersonInfo
            {
                Name = trimmed,
                Type = type,
                SortOrder = order
            });
            order++;
        }
    }

    private async Task<bool> TrySavePrimaryImageAsync(BaseItem item, string? url, CancellationToken cancellationToken)
    {
        if (item.HasImage(ImageType.Primary) || string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var image = await _discogs.DownloadImageAsync(url, cancellationToken).ConfigureAwait(false);
        if (image is null)
        {
            return false;
        }

        await using var stream = new MemoryStream(image.Value.Bytes);
        await _providerManager.SaveImage(item, stream, image.Value.MimeType, ImageType.Primary, null, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static void StampRelease(BaseItem item, DiscogsRelease? release)
    {
        if (release is null)
        {
            return;
        }

        item.ProviderIds["DiscogsRelease"] = release.Id.ToString(CultureInfo.InvariantCulture);
    }

    private static PluginConfiguration Configuration()
    {
        return Plugin.Instance?.Configuration ?? new PluginConfiguration();
    }

    private void Begin(string mode, string target)
    {
        _cancel?.Dispose();
        _cancel = new CancellationTokenSource();
        _running = true;
        _mode = mode;
        _target = target;
        _completed = 0;
        _total = 0;
        _error = null;
        if (mode == "apply")
        {
            _current = target == "artists" ? "Updating artists…" : "Updating albums…";
        }
        else
        {
            _current = target == "artists" ? "Reading artists…" : "Looking up tracks…";
        }

        if (mode == "preview")
        {
            _results.Clear();
        }
    }

    private void Finish()
    {
        lock (_sync)
        {
            _running = false;
            _mode = "idle";
            _cancel?.Dispose();
            _cancel = null;
        }
    }

    private PreviewState CopyState()
    {
        return new PreviewState
        {
            Running = _running,
            Mode = _mode,
            Target = _target,
            Current = _current,
            Completed = _completed,
            Total = _total,
            Error = _error,
            Results = _results.ToList()
        };
    }
}
