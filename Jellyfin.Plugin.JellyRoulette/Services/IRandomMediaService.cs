using Jellyfin.Plugin.JellyRoulette.Models;
using Jellyfin.Database.Implementations.Entities;

namespace Jellyfin.Plugin.JellyRoulette.Services;

/// <summary>
/// Contract for the plugin engine: querying the library and picking a random item.
/// Separating it from the controller keeps HTTP concerns in the controller and
/// allows isolated unit testing.
/// </summary>
public interface IRandomMediaService
{
    /// <summary>
    /// Returns the <see cref="User"/> for the given ID or, if null,
    /// the authenticated user from the current HTTP request.
    /// </summary>
    /// <param name="userId">Optional user ID.</param>
    /// <param name="httpContext">Current HTTP request context.</param>
    /// <returns>The resolved user, or <c>null</c> if unavailable.</returns>
    User? ResolveUser(Guid? userId, Microsoft.AspNetCore.Http.HttpContext httpContext);

    /// <summary>
    /// Lists genres present in the user's library, ordered by item count.
    /// </summary>
    /// <param name="user">User (applies permissions and visible libraries).</param>
    /// <param name="mediaType">Type filter: "movie", "series", or "both".</param>
    /// <param name="libraryId">Optional library ID.</param>
    /// <param name="limit">Maximum number of genres to return.</param>
    /// <returns>List of genres ordered by item count (descending).</returns>
    IReadOnlyList<GenreOptionDto> GetGenres(User? user, string? mediaType, Guid? libraryId, int limit);

    /// <summary>
    /// Lists libraries accessible to the given user (for the library dropdown).
    /// </summary>
    /// <param name="user">Authenticated user whose library permissions apply.</param>
    /// <returns>Libraries with their ID, name, and collection type.</returns>
    IReadOnlyList<LibraryOptionDto> GetLibraries(User? user);

    /// <summary>
    /// Executes a spin: counts matching items, picks one uniformly at random,
    /// and returns a set of candidate posters for the wheel animation.
    /// </summary>
    /// <param name="user">Current user.</param>
    /// <param name="options">Filters requested by the frontend.</param>
    /// <returns>The spin result.</returns>
    SpinResultDto Spin(User? user, RouletteQueryOptions options);
}
