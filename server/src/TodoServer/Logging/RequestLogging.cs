using System.Diagnostics;
using System.Security.Claims;
using TodoServer.Auth;

namespace TodoServer.Logging;

/// <summary>
/// One line per request: "GET /todob2/api/v1/tasks?deltatoken=.. -> 200 12 ms user=ABCD.. app=c5fc..".
/// Query strings of /auth/... are left out (the redirect carries the one-time sign-in code), and so are sharing
/// invitation tokens (/sharing?InvitationToken=.., /invitations/{token}); headers and bodies (tokens, passwords)
/// are never logged.
/// </summary>
public static class RequestLogging
{
    public const string Category = "TodoServer.Requests";

    public static IApplicationBuilder UseRequestLogging(this IApplicationBuilder app)
    {
        var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger(Category);
        return app.Use(async (ctx, next) =>
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                await next();
            }
            finally
            {
                if (logger.IsEnabled(LogLevel.Information))
                {
                    var req = ctx.Request;
                    var query = req.Path.StartsWithSegments("/auth") || req.Path.StartsWithSegments("/sharing")
                        ? "" : req.QueryString.Value;
                    var path = req.Path.Value;
                    if (req.Path.StartsWithSegments(Sync.SyncEndpoints.BasePath + "/invitations", out var rest) &&
                        rest.HasValue && rest.Value != "/accept")
                        path = Sync.SyncEndpoints.BasePath + "/invitations/<token>";
                    var user = ctx.User.FindFirstValue(BearerAuthenticationHandler.UserIdClaim) ?? "-";
                    var device = req.Headers["X-Todo-Request-Id"].FirstOrDefault() ?? "-";
                    var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    logger.LogInformation("{Method} {Path}{Query} -> {Status} {Ms:0} ms user={User} app={Device} ip={Ip}",
                        req.Method, path, query, ctx.Response.StatusCode, ms, user, device,
                        ctx.Connection.RemoteIpAddress);
                }
            }
        });
    }
}
