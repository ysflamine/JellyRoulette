using System.Security.Claims;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.JellyRoulette.Models;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyRoulette.Services;

/// <summary>
/// Implementation of the roulette engine on top of Jellyfin's internal library API.
/// </summary>
/// <remarks>
/// Key design decisions:
/// <list type="bullet">
/// <item><description>
/// <b>True, low-cost randomness.</b> When no runtime filter is active, we run a count-only
/// query (<c>Limit = 0</c>, <c>EnableTotalRecordCount = true</c>), pick a random
/// <c>startIndex</c>, and fetch a small window of items. This gives uniform selection
/// across the entire filtered set in O(1) memory, even for 50,000+ item libraries.
/// </description></item>
/// <item><description>
/// <b>Single window for two purposes:</b> both the winner and filler posters for the
/// wheel animation come from the same window with zero extra queries.
/// </description></item>
/// <item><description>
/// <b>User filters.</b> Passing <see cref="User"/> to <see cref="InternalItemsQuery"/>
/// lets Jellyfin enforce permissions, hidden libraries, and parental controls automatically.
/// </description></item>
/// <item><description>
/// <b>No extras.</b> Trailers, clips, and other extra items are excluded explicitly
/// via <c>ExcludeItemTypes</c>.
/// </description></item>
/// </list>
/// </remarks>
public sealed class RandomMediaService : IRandomMediaService
{
    /// <summary>Filter value: movies only.</summary>
    public const string MediaMovies = "movie";

    /// <summary>Filter value: series only.</summary>
    public const string MediaSeries = "series";

    /// <summary>Filter value: both movies and series.</summary>
    public const string MediaBoth = "both";

    /// <summary>
    /// Claim type used by Jellyfin to identify the authenticated user.
    /// Matches <c>Jellyfin.Api.Constants.InternalClaimTypes.UserId</c>, which lives in
    /// the server assembly rather than public NuGet packages.
    /// </summary>
    private const string UserIdClaimType = "Jellyfin-UserId";

    private static readonly BaseItemKind[] MovieOnly = [BaseItemKind.Movie];
    private static readonly BaseItemKind[] SeriesOnly = [BaseItemKind.Series];
    private static readonly BaseItemKind[] MoviesAndSeries = [BaseItemKind.Movie, BaseItemKind.Series];

    /// <summary>Extra item kinds that should never appear on the roulette.</summary>
    private static readonly BaseItemKind[] Extras =
    [
        BaseItemKind.Trailer,
        BaseItemKind.Video,
        BaseItemKind.Audio,
        BaseItemKind.BoxSet,
        BaseItemKind.Playlist,
        BaseItemKind.Episode,
        BaseItemKind.Season,
        BaseItemKind.Book,
        BaseItemKind.Recording,
        BaseItemKind.Program
    ];

    /// <summary>Fields requested from the DTO service for rendering the result card.</summary>
    private static readonly ItemFields[] DtoFields =
    [
        ItemFields.Genres,
        ItemFields.Overview,
        ItemFields.Tags,
        ItemFields.PrimaryImageAspectRatio
    ];

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IDtoService _dtoService;
    private readonly ILogger<RandomMediaService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="RandomMediaService"/> class.
    /// </summary>
    /// <param name="libraryManager">Library access (queries, views, items).</param>
    /// <param name="userManager">User resolution by ID.</param>
    /// <param name="dtoService">Converts <see cref="BaseItem"/> entities into <see cref="BaseItemDto"/> objects.</param>
    /// <param name="logger">Server logger.</param>
    public RandomMediaService(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IDtoService dtoService,
        ILogger<RandomMediaService> logger)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _dtoService = dtoService;
        _logger = logger;
    }

    /// <inheritdoc />
    public User? ResolveUser(Guid? userId, HttpContext httpContext)
    {
        if (userId is not null && userId != Guid.Empty)
        {
            return _userManager.GetUserById(userId.Value);
        }

        var fromClaims = GetUserIdFromClaims(httpContext.User);
        return fromClaims is null ? null : _userManager.GetUserById(fromClaims.Value);
    }

    /// <inheritdoc />
    public IReadOnlyList<GenreOptionDto> GetGenres(User? user, string? mediaType, Guid? libraryId, int limit)
    {
        var query = BuildQuery(user, mediaType, null, libraryId, unwatchedOnly: false);
        query.Limit = null;
        query.StartIndex = null;
        query.EnableTotalRecordCount = false;

        // ItemCounts populates movie/series counts per genre.
        query.DtoOptions = new DtoOptions
        {
            Fields = [ItemFields.ItemCounts],
            EnableImages = false,
            EnableUserData = false,
            ImageTypeLimit = 0
        };

        var effectiveLimit = Math.Clamp(limit, 1, 500);

        return _libraryManager.GetGenres(query)
            .Items
            .Select(tuple => new GenreOptionDto(
                tuple.Item.Name,
                tuple.ItemCounts.MovieCount,
                tuple.ItemCounts.SeriesCount,
                Math.Max(tuple.ItemCounts.TotalItemCount(), tuple.ItemCounts.MovieCount + tuple.ItemCounts.SeriesCount)))
            .Where(g => !string.IsNullOrWhiteSpace(g.Name) && g.TotalCount > 0)
            .OrderByDescending(g => g.TotalCount)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .Take(effectiveLimit)
            .ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyList<LibraryOptionDto> GetLibraries(User? user)
    {
        if (user is null)
        {
            return [];
        }

        var hasAllFolders = user.HasPermission(PermissionKind.IsAdministrator)
            || user.HasPermission(PermissionKind.EnableAllFolders);

        HashSet<Guid>? enabledFolders = hasAllFolders
            ? null
            : user.GetPreferenceValues<Guid>(PreferenceKind.EnabledFolders).ToHashSet();

        return _libraryManager.GetVirtualFolders()
            .Where(v => Guid.TryParse(v.ItemId, out var id)
                && (hasAllFolders || enabledFolders!.Contains(id)))
            .Select(v => new LibraryOptionDto(
                Guid.Parse(v.ItemId),
                v.Name,
                v.CollectionType?.ToString()))
            .ToArray();
    }

    /// <inheritdoc />
    public SpinResultDto Spin(User? user, RouletteQueryOptions options)
    {
        var maxRuntimeMinutes = options.MaxRuntimeMinutes is > 0 ? options.MaxRuntimeMinutes : null;
        var minYear = options.MinYear is > 0 ? options.MinYear : null;
        var maxYear = options.MaxYear is > 0 ? options.MaxYear : null;
        var minCommunityRating = options.MinCommunityRating is > 0 ? options.MinCommunityRating : null;
        var excludeIds = options.ExcludeIds?
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray() ?? [];

        var baseQuery = BuildQuery(
            user,
            options.MediaType,
            options.Genres,
            options.LibraryId,
            options.UnwatchedOnly ?? false,
            minYear,
            maxYear,
            minCommunityRating,
            excludeIds);

        var appliedFilters = new RouletteFiltersDto(
            NormalizeMediaType(options.MediaType),
            options.UnwatchedOnly ?? false,
            options.Genres ?? [],
            options.LibraryId,
            ResolveItemTypes(options.MediaType).Select(k => k.ToString()).ToArray(),
            maxRuntimeMinutes,
            minYear,
            maxYear,
            minCommunityRating,
            excludeIds.Length > 0 ? excludeIds : null);

        var candidateLimit = Math.Clamp(options.Candidates ?? 24, 1, 60);

        if (maxRuntimeMinutes is not null)
        {
            return SpinWithRuntimeFilter(
                user,
                baseQuery,
                appliedFilters,
                maxRuntimeMinutes.Value,
                excludeIds,
                candidateLimit);
        }

        // ---- 1) Count matching items (lightweight query, no rows fetched)
        var countQuery = CloneForCount(baseQuery);
        var total = _libraryManager.GetItemsResult(countQuery).TotalRecordCount;

        if (total <= 0)
        {
            _logger.LogInformation(
                "JellyRoulette: no matches for {MediaType} genres={Genres} unwatched={Unwatched}",
                appliedFilters.MediaType,
                string.Join('|', appliedFilters.Genres),
                appliedFilters.UnwatchedOnly);

            return new SpinResultDto(null, [], 0, appliedFilters);
        }

        // ---- 2) Pick a random starting index and fetch a window of candidates
        var windowSize = Math.Min(candidateLimit, total);
        var startIndex = total <= windowSize ? 0 : Random.Shared.Next(0, total - windowSize + 1);

        var windowQuery = CloneForFetch(baseQuery, startIndex, windowSize);
        var windowItems = _libraryManager.GetItemsResult(windowQuery).Items;

        var items = new List<BaseItem>(windowItems);

        // If the window came back short (can happen with collapsed boxsets/collections),
        // top it up from the beginning of the result set.
        if (items.Count < windowSize && total > items.Count)
        {
            var fillSize = Math.Min(windowSize - items.Count, total);
            var fillQuery = CloneForFetch(baseQuery, 0, fillSize);
            var seen = items.Select(i => i.Id).ToHashSet();

            foreach (var extra in _libraryManager.GetItemsResult(fillQuery).Items)
            {
                if (seen.Add(extra.Id))
                {
                    items.Add(extra);
                }
            }
        }

        if (items.Count == 0)
        {
            return new SpinResultDto(null, [], total, appliedFilters);
        }

        // ---- 3) Pick the winner uniformly from the fetched window
        var winnerItem = items[Random.Shared.Next(items.Count)];
        return BuildSpinResult(user, baseQuery.DtoOptions, items, winnerItem, total, appliedFilters);
    }

    private SpinResultDto SpinWithRuntimeFilter(
        User? user,
        InternalItemsQuery baseQuery,
        RouletteFiltersDto appliedFilters,
        int maxRuntimeMinutes,
        Guid[] excludeIds,
        int candidateLimit)
    {
        var allQuery = CloneForCount(baseQuery);
        allQuery.Limit = null;
        allQuery.StartIndex = null;
        allQuery.EnableTotalRecordCount = false;
        allQuery.DtoOptions = baseQuery.DtoOptions;
        allQuery.OrderBy = [(ItemSortBy.Name, SortOrder.Ascending)];

        var maxTicks = TimeSpan.FromMinutes(maxRuntimeMinutes).Ticks;
        var excludedSet = excludeIds.Length > 0 ? excludeIds.ToHashSet() : null;

        var matching = _libraryManager.GetItemsResult(allQuery).Items
            .Where(i => i.RunTimeTicks.HasValue
                && i.RunTimeTicks.Value > 0
                && i.RunTimeTicks.Value <= maxTicks
                && (excludedSet is null || !excludedSet.Contains(i.Id)))
            .ToList();

        var total = matching.Count;
        if (total == 0)
        {
            return new SpinResultDto(null, [], 0, appliedFilters);
        }

        var winnerIndex = Random.Shared.Next(total);
        var winnerItem = matching[winnerIndex];

        var items = new List<BaseItem>(Math.Min(candidateLimit, total)) { winnerItem };
        if (total > 1 && candidateLimit > 1)
        {
            var others = matching
                .Where((_, idx) => idx != winnerIndex)
                .OrderBy(_ => Random.Shared.Next())
                .Take(candidateLimit - 1);
            items.AddRange(others);
        }

        return BuildSpinResult(user, baseQuery.DtoOptions, items, winnerItem, total, appliedFilters);
    }

    private SpinResultDto BuildSpinResult(
        User? user,
        DtoOptions dtoOptions,
        List<BaseItem> items,
        BaseItem winnerItem,
        int total,
        RouletteFiltersDto appliedFilters)
    {
        var mapped = _dtoService.GetBaseItemDtos(items, dtoOptions, user);
        var winnerDto = mapped.FirstOrDefault(dto => dto.Id == winnerItem.Id);

        if (winnerDto is null)
        {
            return new SpinResultDto(null, [], total, appliedFilters);
        }

        var winner = MapToDto(winnerDto);
        var candidates = mapped
            .Where(dto => dto.Id != winnerDto.Id)
            .Select(MapToDto)
            .ToArray();

        return new SpinResultDto(winner, candidates, total, appliedFilters);
    }

    /// <summary>
    /// Builds the <see cref="InternalItemsQuery"/> with all user filters.
    /// </summary>
    private InternalItemsQuery BuildQuery(
        User? user,
        string? mediaType,
        string[]? genres,
        Guid? libraryId,
        bool unwatchedOnly,
        int? minYear = null,
        int? maxYear = null,
        double? minCommunityRating = null,
        Guid[]? excludeIds = null)
    {
        var query = new InternalItemsQuery(user)
        {
            Recursive = true,
            IncludeItemTypes = ResolveItemTypes(mediaType),
            ExcludeItemTypes = Extras,
            IsVirtualItem = false,
            CollapseBoxSetItems = false
        };

        if (genres is { Length: > 0 })
        {
            query.Genres = genres
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Select(g => g.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        if (unwatchedOnly)
        {
            // IsPlayed only makes sense with a user; without one, leave it null.
            query.IsPlayed = user is null ? null : false;
        }

        if (libraryId is not null && libraryId != Guid.Empty)
        {
            var folder = _libraryManager.GetItemById(libraryId.Value);
            if (folder is null)
            {
                throw new ArgumentException($"Library {libraryId} does not exist on this server.", nameof(libraryId));
            }

            query.Parent = folder;
        }

        if (minYear is > 0)
        {
            query.MinPremiereDate = new DateTime(minYear.Value, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }

        if (maxYear is > 0)
        {
            query.MaxPremiereDate = new DateTime(maxYear.Value, 12, 31, 23, 59, 59, DateTimeKind.Utc);
        }

        if (minCommunityRating is > 0)
        {
            query.MinCommunityRating = minCommunityRating.Value;
        }

        if (excludeIds is { Length: > 0 })
        {
            query.ExcludeItemIds = excludeIds;
        }

        query.DtoOptions = new DtoOptions
        {
            Fields = DtoFields,
            EnableImages = true,
            EnableUserData = true,
            ImageTypeLimit = 1,
            ImageTypes = [ImageType.Primary]
        };

        return query;
    }

    /// <summary>Lightweight copy of the query for counting only (no pagination or DTOs).</summary>
    private static InternalItemsQuery CloneForCount(InternalItemsQuery source)
    {
        return new InternalItemsQuery(source.User)
        {
            Recursive = source.Recursive,
            IncludeItemTypes = source.IncludeItemTypes,
            ExcludeItemTypes = source.ExcludeItemTypes,
            ExcludeItemIds = source.ExcludeItemIds,
            Genres = source.Genres,
            IsPlayed = source.IsPlayed,
            IsVirtualItem = source.IsVirtualItem,
            CollapseBoxSetItems = source.CollapseBoxSetItems,
            ParentId = source.ParentId,
            ParentType = source.ParentType,
            MinPremiereDate = source.MinPremiereDate,
            MaxPremiereDate = source.MaxPremiereDate,
            MinCommunityRating = source.MinCommunityRating,
            Limit = 0,
            StartIndex = null,
            EnableTotalRecordCount = true,
            DtoOptions = new DtoOptions(false)
        };
    }

    /// <summary>Copy of the query for fetching a specific window of items.</summary>
    private static InternalItemsQuery CloneForFetch(InternalItemsQuery source, int startIndex, int limit)
    {
        var query = CloneForCount(source);
        query.Limit = limit;
        query.StartIndex = startIndex;
        query.EnableTotalRecordCount = true;
        query.DtoOptions = source.DtoOptions;

        // Stable ordering: required for StartIndex to be meaningful.
        query.OrderBy = [(ItemSortBy.Name, SortOrder.Ascending)];

        return query;
    }

    /// <summary>Translates the frontend string to Jellyfin item kinds.</summary>
    private static BaseItemKind[] ResolveItemTypes(string? mediaType)
        => NormalizeMediaType(mediaType) switch
        {
            MediaMovies => MovieOnly,
            MediaSeries => SeriesOnly,
            _ => MoviesAndSeries
        };

    /// <summary>Normalizes/validates the mediaType parameter (case- and alias-tolerant).</summary>
    private static string NormalizeMediaType(string? mediaType)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
        {
            return MediaBoth;
        }

        return mediaType.Trim().ToLowerInvariant() switch
        {
            "movie" or "movies" or "pelicula" or "película" or "peliculas" or "películas" => MediaMovies,
            "series" or "serie" or "tv" or "tvshow" or "show" => MediaSeries,
            _ => MediaBoth
        };
    }

    /// <summary>Maps an internal BaseItemDto into our flat DTO.</summary>
    private static RouletteItemDto MapToDto(BaseItemDto dto)
    {
        return new RouletteItemDto(
            dto.Id,
            dto.Name ?? string.Empty,
            dto.Type.ToString(),
            dto.ProductionYear,
            Truncate(dto.Overview, 600),
            dto.Genres ?? [],
            dto.CommunityRating,
            dto.OfficialRating,
            dto.RunTimeTicks.HasValue
                ? (int)Math.Round(dto.RunTimeTicks.Value / (double)TimeSpan.TicksPerMinute)
                : null,
            dto.ImageTags?.ContainsKey(ImageType.Primary) ?? false,
            dto.UserData?.Played ?? false,
            dto.UserData?.IsFavorite ?? false);
    }

    /// <summary>Truncates long synopses so mobile payloads stay compact.</summary>
    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Length <= maxLength
            ? value
            : string.Concat(value.AsSpan(0, maxLength - 1), "…");
    }

    /// <summary>
    /// Extracts the user ID from the request claims.
    /// Equivalent to the server's <c>HttpContext.User.GetUserId()</c> extension,
    /// which is not part of public NuGet packages.
    /// </summary>
    private static Guid? GetUserIdFromClaims(ClaimsPrincipal principal)
    {
        var value = principal
            .Claims
            .FirstOrDefault(c =>
                c.Type.Equals(UserIdClaimType, StringComparison.OrdinalIgnoreCase)
                || c.Type.Equals(ClaimTypes.NameIdentifier, StringComparison.OrdinalIgnoreCase))
            ?.Value;

        return Guid.TryParse(value, out var parsed) ? parsed : null;
    }
}
