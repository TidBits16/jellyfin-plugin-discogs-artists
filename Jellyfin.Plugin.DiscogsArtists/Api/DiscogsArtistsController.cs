using Jellyfin.Plugin.DiscogsArtists.Discogs;
using Jellyfin.Plugin.DiscogsArtists.LastFm;
using Jellyfin.Plugin.DiscogsArtists.Library;
using Jellyfin.Plugin.DiscogsArtists.MusicBrainz;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.DiscogsArtists.Api;

/// <summary>
/// Settings-page API for previewing and applying Discogs artist credits.
/// </summary>
[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("DiscogsArtists")]
public class DiscogsArtistsController : ControllerBase
{
    private readonly ArtistLibraryService _library;
    private readonly DiscogsClient _discogs;
    private readonly MusicBrainzClient _musicBrainz;
    private readonly LastFmClient _lastFm;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiscogsArtistsController"/> class.
    /// </summary>
    /// <param name="library">Library preview service.</param>
    /// <param name="discogs">Discogs client, including the on-disk lookup cache.</param>
    /// <param name="musicBrainz">MusicBrainz client.</param>
    /// <param name="lastFm">Last.fm client.</param>
    public DiscogsArtistsController(ArtistLibraryService library, DiscogsClient discogs, MusicBrainzClient musicBrainz, LastFmClient lastFm)
    {
        _library = library;
        _discogs = discogs;
        _musicBrainz = musicBrainz;
        _lastFm = lastFm;
    }

    /// <summary>
    /// Gets the album the plugin is working on, plus the rows finished so far.
    /// </summary>
    /// <returns>The live preview state.</returns>
    [HttpGet("Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PreviewState> GetStatus()
    {
        return Ok(_library.GetState());
    }

    /// <summary>
    /// Starts a library preview.
    /// </summary>
    /// <returns>Accepted, or a conflict when a pass is already running.</returns>
    /// <summary>
    /// Starts the music action: album credits and missing cover art.
    /// </summary>
    /// <returns>Accepted, or a conflict when a pass is already running.</returns>
    [HttpPost("Music/Preview")]
    [HttpPost("Preview")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult StartMusicPreview()
    {
        return Start(_library.TryStartPreview());
    }

    /// <summary>
    /// Starts the artist action: missing photos and biographies.
    /// </summary>
    /// <returns>Accepted, or a conflict when a pass is already running.</returns>
    [HttpPost("Artists/Preview")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult StartArtistPreview()
    {
        return Start(_library.TryStartArtistPreview());
    }

    /// <summary>
    /// Looks up one album without scanning the library.
    /// </summary>
    /// <param name="request">Album and artist credit.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The preview row.</returns>
    [HttpPost("Lookup")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ArtistPreviewRow>> Lookup([FromBody] LookupRequest request, CancellationToken cancellationToken)
    {
        var row = await _library.LookupAsync(request.Album ?? string.Empty, request.Artist ?? string.Empty, cancellationToken).ConfigureAwait(false);
        return Ok(row);
    }

    /// <summary>
    /// Writes the previewed album credits and missing cover art.
    /// </summary>
    /// <param name="request">Album ids to update.</param>
    /// <returns>Accepted, or a conflict when a pass is already running.</returns>
    [HttpPost("Music/Apply")]
    [HttpPost("Apply")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult ApplyMusic([FromBody] ApplyRequest request)
    {
        return Start(_library.TryStartApply(request.ItemIds ?? []));
    }

    /// <summary>
    /// Writes missing artist photos and biographies from Discogs.
    /// </summary>
    /// <param name="request">Artist ids to update.</param>
    /// <returns>Accepted, or a conflict when a pass is already running.</returns>
    [HttpPost("Artists/Apply")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult ApplyArtists([FromBody] ApplyRequest request)
    {
        return Start(_library.TryStartArtistApply(request.ItemIds ?? []));
    }

    /// <summary>
    /// Looks up one artist without scanning the library.
    /// </summary>
    /// <param name="request">Artist name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The preview row.</returns>
    [HttpPost("Artists/Lookup")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ArtistPreviewRow>> LookupArtist([FromBody] ArtistLookupRequest request, CancellationToken cancellationToken)
    {
        var row = await _library.LookupArtistAsync(request.Name ?? string.Empty, cancellationToken).ConfigureAwait(false);
        return Ok(row);
    }

    /// <summary>
    /// Deletes saved Discogs lookups.
    /// </summary>
    /// <returns>Confirmation that the cache file is gone.</returns>
    [HttpPost("Cache/Clear")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult ClearCache()
    {
        _discogs.ClearCache();
        _musicBrainz.ClearCache();
        _lastFm.ClearCache();
        return Ok(new { cleared = true });
    }

    /// <summary>
    /// Stops the running pass.
    /// </summary>
    /// <returns>No content.</returns>
    [HttpPost("Cancel")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult Cancel()
    {
        _library.TryCancel();
        return NoContent();
    }

    private ActionResult Start(bool started)
    {
        if (!started)
        {
            return Conflict(new { message = "A Discogs pass is already running." });
        }

        return Accepted();
    }
}

/// <summary>
/// A one-off artist lookup from the settings page.
/// </summary>
public sealed class ArtistLookupRequest
{
    /// <summary>
    /// Gets or sets the artist name.
    /// </summary>
    public string? Name { get; set; }
}

/// <summary>
/// A one-off album lookup from the settings page.
/// </summary>
public sealed class LookupRequest
{
    /// <summary>
    /// Gets or sets the album name.
    /// </summary>
    public string? Album { get; set; }

    /// <summary>
    /// Gets or sets the artist credit to match.
    /// </summary>
    public string? Artist { get; set; }
}
