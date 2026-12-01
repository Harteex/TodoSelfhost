using Microsoft.EntityFrameworkCore;
using TodoServer.Auth;
using TodoServer.Data;

namespace TodoServer.Profile;

/// <summary>
/// User profile the app fetches after sign-in (UserProfileProvider, auth/A2 + m2).
/// The app picks one of two APIs by feature flag, so both are served. If either fails, the
/// app falls back to showing just the username.
/// </summary>
public static class ProfileEndpoints
{
    // MSA "adult" age group (what the real service returned for the test account).
    private const int AgeGroupAdult = 3;

    public static void MapProfileEndpoints(this IEndpointRouteBuilder app)
    {
        // Substrate profile API: m2.b() -> GET profile/v1.0/me/profile
        app.MapGet("/profile/v1.0/me/profile", async (HttpContext ctx, TodoDbContext db) =>
        {
            var u = await CurrentUserAsync(ctx, db);
            return Results.Json(new
            {
                names = new[]
                {
                    new { givenName = u.GivenName, lastName = u.LastName, displayName = DisplayName(u) },
                },
                accounts = new[]
                {
                    new { passportMemberName = u.Username, userPrincipalName = u.Username, ageGroup = AgeGroupAdult },
                },
            });
        }).RequireAuthorization();

        // Graph-style API: m2.a() -> GET {api_version}/me
        app.MapGet("/{version:regex(^(v1\\.0|beta)$)}/me", async (HttpContext ctx, TodoDbContext db) =>
        {
            var u = await CurrentUserAsync(ctx, db);
            return Results.Json(new
            {
                id = u.UserId,
                userPrincipalName = u.Username,
                displayName = DisplayName(u),
                givenName = u.GivenName,
                surname = u.LastName,
                ageGroup = AgeGroupAdult,
            });
        }).RequireAuthorization();

        // No avatars: the app shows initials on 404.
        app.MapGet("/imageB2/v1.0/me/image/$value", () => Results.NotFound()).RequireAuthorization();
    }

    private static string DisplayName(User u) =>
        $"{u.GivenName} {u.LastName}".Trim() is { Length: > 0 } n ? n : u.Username;

    private static async Task<User> CurrentUserAsync(HttpContext ctx, TodoDbContext db) =>
        await db.Users.AsNoTracking().SingleAsync(x => x.Id == ctx.User.UserPk());
}
