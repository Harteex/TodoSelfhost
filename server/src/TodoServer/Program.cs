using System.IO.Compression;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TodoServer;
using TodoServer.Auth;
using TodoServer.Backup;
using TodoServer.Cli;
using TodoServer.Data;
using TodoServer.Logging;
using TodoServer.Profile;
using TodoServer.Sync;

bool isCli = args is ["user", ..] or ["backup", ..];
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = isCli ? [] : args,
    // appsettings.json next to the binary, independent of the working directory.
    // (Relative SQLite paths still resolve against the working directory.)
    ContentRootPath = AppContext.BaseDirectory,
});

// Daily log file next to the data (web server only, not the user/backup commands).
var fileLogging = builder.Configuration.GetSection(ServerOptions.Section).Get<ServerOptions>() ?? new ServerOptions();
if (!isCli && !string.IsNullOrWhiteSpace(fileLogging.LogDirectory))
{
    builder.Logging.AddProvider(new FileLoggerProvider(
        DataPaths.NextToDatabase(builder.Configuration, fileLogging.LogDirectory),
        fileLogging.LogRetentionDays, TimeProvider.System));
}

builder.Services.AddOptions<ServerOptions>()
    .Bind(builder.Configuration.GetSection(ServerOptions.Section))
    .Validate(o => { o.Validate(); return true; })
    .ValidateOnStart();

builder.Services.AddDbContext<TodoDbContext>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("Default") ?? "Data Source=todo.db"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<SyncStore>();
builder.Services.AddSingleton<SyncLock>();
builder.Services.AddSingleton<RealtimeHub>();
builder.Services.AddSingleton<BackupService>();

builder.Services.AddAuthentication(BearerAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, BearerAuthenticationHandler>(BearerAuthenticationHandler.SchemeName, null);
builder.Services.AddAuthorization();

// gzip for sync JSON (a 2000-task list is ~2.4 MB raw, ~10x smaller compressed; the app sends
// Accept-Encoding: gzip). Only applied to the sync API, see UseWhen below.
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.MimeTypes = ["application/json"];
    o.Providers.Add<GzipCompressionProvider>();
});
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(AuthEndpoints.RateLimitPolicy, ctx =>
    {
        var limit = ctx.RequestServices.GetRequiredService<IOptions<ServerOptions>>().Value.AuthRequestsPerMinute;
        return RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1) });
    });
});

// Runs behind a TLS-terminating reverse proxy on the same host (X-Forwarded-For/Proto from loopback).
builder.Services.Configure<ForwardedHeadersOptions>(o =>
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);

var app = builder.Build();

using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<TodoDbContext>().Database.MigrateAsync();

if (isCli)
{
    return args[0] == "backup"
        ? BackupCli.Run(app.Services)
        : await AdminCli.RunAsync(app.Services, args[1..]);
}

app.UseForwardedHeaders();
app.UseRequestLogging();
app.Use(async (ctx, next) =>
{
    if (!ctx.RequestServices.GetRequiredService<IOptions<ServerOptions>>().Value.RequireHttps)
    {
        await next();
        return;
    }
    if (!ctx.Request.IsHttps)
    {
        if (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method))
            ctx.Response.Redirect($"https://{ctx.Request.Host.Host}{ctx.Request.PathBase}{ctx.Request.Path}{ctx.Request.QueryString}", permanent: true);
        else
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    ctx.Response.Headers.StrictTransportSecurity = "max-age=31536000";
    await next();
});
// Sync data only: not the sign-in/token responses, and never the /realtime stream (must not be buffered).
app.UseWhen(
    ctx => ctx.Request.Path.StartsWithSegments(SyncEndpoints.BasePath) &&
           !ctx.Request.Path.StartsWithSegments(SyncEndpoints.BasePath + "/realtime"),
    b => b.UseResponseCompression());
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => "Todo server");
// The patched app checks this before signing in, to tell "not a To Do server" from a typo in the address.
app.MapGet("/.well-known/todo-server", () => Results.Json(new { Server = "todo-selfhost", Version = 1 }));
app.MapAuthEndpoints();
app.MapProfileEndpoints();
app.MapSyncEndpoints();
app.MapSharingPage();

await app.RunAsync();
return 0;

public partial class Program;
