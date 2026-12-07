using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.DiscogsArtists.Discogs;

/// <summary>
/// Discogs database search response.
/// </summary>
public sealed class DiscogsSearchResponse
{
    /// <summary>
    /// Gets or sets the search hits.
    /// </summary>
    [JsonPropertyName("results")]
    public List<DiscogsSearchResult> Results { get; set; } = [];
}

/// <summary>
/// One Discogs search hit.
/// </summary>
public sealed class DiscogsSearchResult
{
    /// <summary>
    /// Gets or sets the release id.
    /// </summary>
    [JsonPropertyName("id")]
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the combined "Artist - Title" label.
    /// </summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>
    /// Gets or sets the formats, such as Album or Single.
    /// </summary>
    [JsonPropertyName("format")]
    public List<string>? Format { get; set; }
}

/// <summary>
/// A Discogs release, including the separate artist credits.
/// </summary>
public sealed class DiscogsRelease
{
    /// <summary>
    /// Gets or sets the release id.
    /// </summary>
    [JsonPropertyName("id")]
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the release title.
    /// </summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>
    /// Gets or sets the release date. Discogs sends either a year or a full date.
    /// </summary>
    [JsonPropertyName("released")]
    [JsonConverter(typeof(FlexibleStringConverter))]
    public string? Released { get; set; }

    /// <summary>
    /// Gets or sets the thumbnail URL.
    /// </summary>
    [JsonPropertyName("thumb")]
    public string? Thumb { get; set; }

    /// <summary>
    /// Gets or sets release images, including the cover.
    /// </summary>
    [JsonPropertyName("images")]
    public List<DiscogsImage> Images { get; set; } = [];

    /// <summary>
    /// Gets or sets the album artists. Each entry is one artist. <see cref="DiscogsArtistCredit.Join"/> is only the punctuation between them.
    /// </summary>
    [JsonPropertyName("artists")]
    public List<DiscogsArtistCredit> Artists { get; set; } = [];

    /// <summary>
    /// Gets or sets the Discogs genres.
    /// </summary>
    [JsonPropertyName("genres")]
    public List<string> Genres { get; set; } = [];

    /// <summary>
    /// Gets or sets the Discogs styles.
    /// </summary>
    [JsonPropertyName("styles")]
    public List<string> Styles { get; set; } = [];

    /// <summary>
    /// Gets or sets the track list.
    /// </summary>
    [JsonPropertyName("tracklist")]
    public List<DiscogsTrack> Tracklist { get; set; } = [];
}

/// <summary>
/// One artist on a Discogs release or track.
/// </summary>
public sealed class DiscogsArtistCredit
{
    /// <summary>
    /// Gets or sets the Discogs artist id.
    /// </summary>
    [JsonPropertyName("id")]
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the artist name, including a disambiguation suffix such as " (2)" when Discogs needs one.
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets the name as printed on this release.
    /// </summary>
    [JsonPropertyName("anv")]
    public string? Anv { get; set; }

    /// <summary>
    /// Gets or sets the join phrase that follows this artist, such as "; " or " &amp; ".
    /// </summary>
    [JsonPropertyName("join")]
    public string? Join { get; set; }
}

/// <summary>
/// One Discogs track.
/// </summary>
public sealed class DiscogsTrack
{
    /// <summary>
    /// Gets or sets the track title.
    /// </summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>
    /// Gets or sets the track type. Headings are not songs.
    /// </summary>
    [JsonPropertyName("type_")]
    public string? Type { get; set; }

    /// <summary>
    /// Gets or sets track artists when they differ from the album credit.
    /// </summary>
    [JsonPropertyName("artists")]
    public List<DiscogsArtistCredit>? Artists { get; set; }
}

/// <summary>
/// A Discogs artist, including photos and the biography.
/// </summary>
public sealed class DiscogsArtist
{
    /// <summary>
    /// Gets or sets the artist id.
    /// </summary>
    [JsonPropertyName("id")]
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the artist name.
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets the biography. Discogs stores this with its own markup.
    /// </summary>
    [JsonPropertyName("profile")]
    public string? Profile { get; set; }

    /// <summary>
    /// Gets or sets artist images.
    /// </summary>
    [JsonPropertyName("images")]
    public List<DiscogsImage> Images { get; set; } = [];
}

/// <summary>
/// One image attached to a Discogs release or artist.
/// </summary>
public sealed class DiscogsImage
{
    /// <summary>
    /// Gets or sets the image role, usually "primary".
    /// </summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    /// <summary>
    /// Gets or sets the full image URL.
    /// </summary>
    [JsonPropertyName("uri")]
    public string? Uri { get; set; }

    /// <summary>
    /// Gets or sets the 150px image URL.
    /// </summary>
    [JsonPropertyName("uri150")]
    public string? Uri150 { get; set; }
}

/// <summary>
/// Image bytes downloaded from Discogs.
/// </summary>
/// <param name="Bytes">The file contents.</param>
/// <param name="MimeType">The content type.</param>
public readonly record struct DiscogsImageFile(byte[] Bytes, string MimeType);

/// <summary>
/// Picks a full image and a thumbnail from a Discogs image list.
/// </summary>
public static class DiscogsImages
{
    /// <summary>
    /// Chooses the primary image when Discogs has one.
    /// </summary>
    /// <param name="images">Images on the release or artist.</param>
    /// <param name="thumb">Fallback thumbnail.</param>
    /// <returns>The full URL and a smaller preview URL.</returns>
    public static (string? Full, string? Thumb) Pick(IEnumerable<DiscogsImage>? images, string? thumb)
    {
        var list = images?.ToList() ?? [];
        var primary = list.FirstOrDefault(image => string.Equals(image.Type, "primary", StringComparison.OrdinalIgnoreCase))
            ?? list.FirstOrDefault();
        var full = Https(primary?.Uri) ?? Https(thumb);
        var small = Https(primary?.Uri150) ?? full;
        return (full, small);
    }

    private static string? Https(string? url)
    {
        return !string.IsNullOrWhiteSpace(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? url
            : null;
    }
}

/// <summary>
/// Reads a JSON string or number into a string. Discogs mixes both for years.
/// </summary>
public sealed class FlexibleStringConverter : JsonConverter<string?>
{
    /// <inheritdoc />
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => reader.TryGetInt64(out var number)
                ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : reader.GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture),
            JsonTokenType.Null => null,
            _ => throw new JsonException("Expected a string or number.")
        };
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStringValue(value);
    }
}
