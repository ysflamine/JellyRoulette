namespace Jellyfin.Plugin.JellyRoulette.Models;

/// <summary>
/// Filters sent by the frontend to the API. Declared as a <c>record</c> because
/// they are immutable data transfer objects (DTOs).
/// </summary>
/// <param name="MediaType">Media type: <c>movie</c>, <c>series</c>, or <c>both</c>.</param>
/// <param name="UnwatchedOnly">If <c>true</c>, only items not yet watched by the current user are returned.</param>
/// <param name="LibraryId">Optional library/folder GUID to scope the query.</param>
/// <param name="Genres">Genre names as stored by Jellyfin.</param>
/// <param name="Candidates">How many posters to return for animating the wheel (in addition to the winner).</param>
/// <param name="MaxRuntimeMinutes">Optional maximum runtime in minutes.</param>
/// <param name="MinYear">Optional minimum release year (inclusive).</param>
/// <param name="MaxYear">Optional maximum release year (inclusive).</param>
/// <param name="MinCommunityRating">Optional minimum community rating (0-10).</param>
/// <param name="ExcludeIds">Optional item IDs to exclude for the current session.</param>
public sealed record RouletteQueryOptions(
    string? MediaType,
    bool? UnwatchedOnly,
    Guid? LibraryId,
    string[]? Genres,
    int? Candidates,
    int? MaxRuntimeMinutes = null,
    int? MinYear = null,
    int? MaxYear = null,
    double? MinCommunityRating = null,
    Guid[]? ExcludeIds = null);

/// <summary>
/// Lightweight, flattened version of <c>BaseItemDto</c>.
/// Returns only what the roulette UI needs for a compact payload and stable contract.
/// </summary>
/// <param name="Id">Item identifier.</param>
/// <param name="Name">Title.</param>
/// <param name="Type">"Movie" or "Series".</param>
/// <param name="Year">Release year.</param>
/// <param name="Overview">Synopsis.</param>
/// <param name="Genres">Genres.</param>
/// <param name="CommunityRating">Community rating (0-10).</param>
/// <param name="OfficialRating">Parental/content rating (PG-13, R...).</param>
/// <param name="RunTimeMinutes">Runtime in minutes.</param>
/// <param name="HasPrimaryImage">Whether the item has a primary poster image.</param>
/// <param name="Played">Whether the current user has watched it.</param>
/// <param name="IsFavorite">Whether the current user marked it as a favorite.</param>
public sealed record RouletteItemDto(
    Guid Id,
    string Name,
    string Type,
    int? Year,
    string? Overview,
    string[] Genres,
    float? CommunityRating,
    string? OfficialRating,
    int? RunTimeMinutes,
    bool HasPrimaryImage,
    bool Played,
    bool IsFavorite);

/// <summary>
/// An available genre in the library, with item counts for sorting/limiting.
/// </summary>
/// <param name="Name">Internal genre name (to send back in the filter).</param>
/// <param name="MovieCount">Number of movies with this genre.</param>
/// <param name="SeriesCount">Number of series with this genre.</param>
/// <param name="TotalCount">Total matching items.</param>
public sealed record GenreOptionDto(
    string Name,
    int MovieCount,
    int SeriesCount,
    int TotalCount);

/// <summary>
/// A library visible to the user (for the "Library" dropdown).
/// </summary>
/// <param name="Id">View/library GUID.</param>
/// <param name="Name">Display name.</param>
/// <param name="CollectionType">Collection type: movies, tvshows, mixed...</param>
public sealed record LibraryOptionDto(
    Guid Id,
    string Name,
    string? CollectionType);

/// <summary>
/// Full response from <c>GET /JellyRoulette/Spin</c>.
/// </summary>
/// <param name="Winner">The randomly chosen item, or <c>null</c> if there are no matches.</param>
/// <param name="Candidates">Filler posters for the animation (excluding the winner).</param>
/// <param name="TotalMatches">How many items match the active filters.</param>
/// <param name="Filters">Echo of the normalized filters applied by the server.</param>
public sealed record SpinResultDto(
    RouletteItemDto? Winner,
    IReadOnlyList<RouletteItemDto> Candidates,
    int TotalMatches,
    RouletteFiltersDto Filters);

/// <summary>
/// Normalized echo of the filters actually applied by the server.
/// </summary>
/// <param name="MediaType">Resolved media type.</param>
/// <param name="UnwatchedOnly">Whether watched items were filtered out.</param>
/// <param name="Genres">Applied genres.</param>
/// <param name="LibraryId">Applied library ID.</param>
/// <param name="IncludeItemTypes">Queried item types.</param>
/// <param name="MaxRuntimeMinutes">Applied maximum runtime in minutes.</param>
/// <param name="MinYear">Applied minimum release year.</param>
/// <param name="MaxYear">Applied maximum release year.</param>
/// <param name="MinCommunityRating">Applied minimum community rating.</param>
/// <param name="ExcludeIds">Applied excluded item IDs.</param>
public sealed record RouletteFiltersDto(
    string MediaType,
    bool UnwatchedOnly,
    string[] Genres,
    Guid? LibraryId,
    string[] IncludeItemTypes,
    int? MaxRuntimeMinutes = null,
    int? MinYear = null,
    int? MaxYear = null,
    double? MinCommunityRating = null,
    Guid[]? ExcludeIds = null);
