using Jellyfin.Plugin.JellyRoulette.Models;
using Jellyfin.Plugin.JellyRoulette.Services;
using Jellyfin.Database.Implementations.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyRoulette.Controllers;

/// <summary>
/// REST API for the plugin. Jellyfin automatically discovers any public class
/// inheriting from <see cref="ControllerBase"/> inside the plugin assembly.
/// </summary>
/// <remarks>
/// Exposed routes:
/// <list type="bullet">
///   <item><description><c>GET /JellyRoulette/Genres</c> → available genres with counts.</description></item>
///   <item><description><c>GET /JellyRoulette/Libraries</c> → libraries for the dropdown.</description></item>
///   <item><description><c>GET /JellyRoulette/Spin</c> → picks a random item and returns posters for the animation.</description></item>
///   <item><description><c>GET /JellyRoulette/Info</c> → plugin version and UI defaults.</description></item>
/// </list>
/// All routes require an authenticated session (<c>[Authorize]</c>).
/// </remarks>
[ApiController]
[Route("JellyRoulette")]
[Authorize]
[Produces("application/json")]
public class RandomMediaController : ControllerBase
{
    private readonly IRandomMediaService _randomMedia;
    private readonly ILogger<RandomMediaController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="RandomMediaController"/> class.
    /// </summary>
    /// <param name="randomMedia">Random selection engine.</param>
    /// <param name="logger">Server logger.</param>
    public RandomMediaController(IRandomMediaService randomMedia, ILogger<RandomMediaController> logger)
    {
        _randomMedia = randomMedia;
        _logger = logger;
    }

    /// <summary>
    /// Gets the genres present in the library, ordered by item count.
    /// </summary>
    /// <param name="mediaType">Optional: "movie", "series", or "both".</param>
    /// <param name="libraryId">Optional: library GUID.</param>
    /// <param name="limit">Maximum number of genres (defaults to the plugin configuration).</param>
    /// <returns>List of <see cref="GenreOptionDto"/>.</returns>
    /// <response code="200">Genres returned.</response>
    /// <response code="401">No valid session.</response>
    [HttpGet("Genres")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<GenreOptionDto>>> GetGenres(
        [FromQuery] string? mediaType = null,
        [FromQuery] Guid? libraryId = null,
        [FromQuery] int? limit = null)
    {
        var user = ResolveCurrentUser();
        if (user is null)
        {
            return Unauthorized("Could not determine the Jellyfin user for this request.");
        }

        var max = limit ?? Plugin.Instance?.Configuration.MaxGenreChips ?? 40;

        var genres = await Task.Run(() => _randomMedia.GetGenres(user, mediaType, libraryId, max), HttpContext.RequestAborted)
            .ConfigureAwait(false);

        return Ok(genres);
    }

    /// <summary>
    /// Gets the libraries accessible to the current user.
    /// </summary>
    /// <returns>List of <see cref="LibraryOptionDto"/>.</returns>
    /// <response code="200">Libraries returned.</response>
    /// <response code="401">No valid session.</response>
    [HttpGet("Libraries")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<LibraryOptionDto>>> GetLibraries()
    {
        var user = ResolveCurrentUser();
        if (user is null)
        {
            return Unauthorized("Could not determine the Jellyfin user for this request.");
        }

        var libraries = await Task.Run(() => _randomMedia.GetLibraries(user), HttpContext.RequestAborted)
            .ConfigureAwait(false);

        return Ok(libraries);
    }

    /// <summary>
    /// Spins the roulette: returns a randomly chosen item matching the filters
    /// along with a set of candidate posters for the animation.
    /// </summary>
    /// <param name="mediaType">"movie", "series", or "both".</param>
    /// <param name="unwatchedOnly"><c>true</c> to exclude items already watched by the current user.</param>
    /// <param name="libraryId">Optional library GUID to scope the query.</param>
    /// <param name="genres">Comma-separated internal genre names (combined with OR).</param>
    /// <param name="candidates">How many posters to return for the animation (1-60).</param>
    /// <param name="maxRuntimeMinutes">Optional maximum runtime in minutes.</param>
    /// <param name="minYear">Optional minimum release year (inclusive).</param>
    /// <param name="maxYear">Optional maximum release year (inclusive).</param>
    /// <param name="minRating">Optional minimum community rating (0-10).</param>
    /// <param name="excludeIds">Optional comma-separated item GUIDs to exclude for the session.</param>
    /// <returns>A <see cref="SpinResultDto"/>.</returns>
    /// <response code="200">Spin completed (winner may be <c>null</c> if there are no matches).</response>
    /// <response code="400">Invalid parameters (e.g., unknown library).</response>
    /// <response code="401">No valid session.</response>
    [HttpGet("Spin")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<SpinResultDto>> Spin(
        [FromQuery] string? mediaType = null,
        [FromQuery] bool? unwatchedOnly = null,
        [FromQuery] Guid? libraryId = null,
        [FromQuery] string? genres = null,
        [FromQuery] int? candidates = null,
        [FromQuery] int? maxRuntimeMinutes = null,
        [FromQuery] int? minYear = null,
        [FromQuery] int? maxYear = null,
        [FromQuery] double? minRating = null,
        [FromQuery] string? excludeIds = null)
    {
        var user = ResolveCurrentUser();
        if (user is null)
        {
            return Unauthorized("Could not determine the Jellyfin user for this request.");
        }

        var genreList = string.IsNullOrWhiteSpace(genres)
            ? []
            : genres.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var excludedList = string.IsNullOrWhiteSpace(excludeIds)
            ? []
            : excludeIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty)
                .Where(g => g != Guid.Empty)
                .Distinct()
                .ToArray();

        var options = new RouletteQueryOptions(
            mediaType,
            unwatchedOnly,
            libraryId,
            genreList,
            candidates,
            maxRuntimeMinutes,
            minYear,
            maxYear,
            minRating,
            excludedList);

        try
        {
            var result = await Task.Run(() => _randomMedia.Spin(user, options), HttpContext.RequestAborted)
                .ConfigureAwait(false);

            if (result.Winner is null)
            {
                return Ok(result);
            }

            _logger.LogDebug(
                "JellyRoulette: winner {Name} ({Type}) from {Total} matches for {User}",
                result.Winner.Name,
                result.Winner.Type,
                result.TotalMatches,
                user.Username);

            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    /// <summary>
    /// Plugin status: version and settings affecting the injected UI.
    /// </summary>
    /// <returns>Version, UI settings, and default filter values.</returns>
    [HttpGet("Info")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<object> GetInfo()
    {
        var config = Plugin.Instance?.Configuration;

        return Ok(new
        {
            name = Plugin.Instance?.Name ?? "JellyRoulette",
            version = Plugin.VersionString,
            id = Plugin.Instance?.Id.ToString(),
            ui = new
            {
                enableInjection = config?.EnableUiInjection ?? true,
                floatingButton = (config?.FloatingButtonMode ?? Configuration.FloatingButtonMode.Auto).ToString(),
                spinDurationMs = config?.SpinDurationMs ?? 4200,
                candidates = config?.WheelCandidates ?? 28
            },
            defaults = new
            {
                mediaType = config?.DefaultMediaType ?? "both",
                unwatchedOnly = config?.DefaultUnwatchedOnly ?? false,
                maxGenreChips = config?.MaxGenreChips ?? 40
            }
        });
    }

    private User? ResolveCurrentUser()
        => _randomMedia.ResolveUser(null, HttpContext);
}
