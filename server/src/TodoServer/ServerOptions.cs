namespace TodoServer;

/// <summary>Configuration section "Todo". See appsettings.json.</summary>
public sealed class ServerOptions
{
    public const string Section = "Todo";

    /// <summary>OAuth client id the app sends (legacy MSA client of the To Do app).</summary>
    public string ClientId { get; set; } = "000000004C18365E";

    /// <summary>
    /// Redirect URI the patched app uses, e.g. https://todo.example.com/auth/oauth20_desktop.srf.
    /// Must be lowercase (the app lowercases the URL before matching) and must not contain "code"
    /// (the app finds the code with indexOf("code")).
    /// </summary>
    public string RedirectUri { get; set; } = "";

    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Refresh tokens expire after this long without use (sliding).</summary>
    public TimeSpan RefreshTokenIdleLifetime { get; set; } = TimeSpan.FromDays(180);

    public TimeSpan AuthCodeLifetime { get; set; } = TimeSpan.FromMinutes(5);

    public int MaxFailedLogins { get; set; } = 5;
    public TimeSpan LockoutDuration { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Login form + token endpoint requests per client IP per minute.</summary>
    public int AuthRequestsPerMinute { get; set; } = 20;

    /// <summary>
    /// Refuse plain-HTTP requests (GET/HEAD are redirected to https, anything else gets 400) and send
    /// HSTS. Turn on in production when the site also has an HTTP binding (e.g. for Let's Encrypt).
    /// </summary>
    public bool RequireHttps { get; set; }

    /// <summary>
    /// Optional "https://host" used for the absolute DeltaLinks the app follows. Default: the request's
    /// scheme and host (right for IIS / a proxy that forwards the Host header).
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>Where "TodoServer backup" writes copies. A relative path is relative to the database's folder.</summary>
    public string BackupDirectory { get; set; } = "backups";

    /// <summary>"TodoServer backup" deletes its copies older than this many days (the newest is always kept).</summary>
    public int BackupRetentionDays { get; set; } = 30;

    /// <summary>Daily log files (todo-yyyyMMdd.log). Relative = relative to the database's folder; empty = no log file.</summary>
    public string LogDirectory { get; set; } = "logs";

    /// <summary>Log files older than this many days are deleted.</summary>
    public int LogRetentionDays { get; set; } = 30;

    /// <summary>How often GET /realtime sends {"Type":"KeepAlive"} when nothing changes.</summary>
    public TimeSpan RealtimeKeepAlive { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>GET /realtime is closed after this long; the app reconnects (and syncs).</summary>
    public TimeSpan RealtimeMaxDuration { get; set; } = TimeSpan.FromMinutes(4);

    internal void Validate()
    {
        if (!Uri.TryCreate(RedirectUri, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Todo:RedirectUri must be an absolute https URL.");
        if (RedirectUri != RedirectUri.ToLowerInvariant())
            throw new InvalidOperationException("Todo:RedirectUri must be lowercase (the app lowercases before matching).");
        if (RedirectUri.Contains("code", StringComparison.Ordinal))
            throw new InvalidOperationException("Todo:RedirectUri must not contain \"code\" (the app locates the code with indexOf(\"code\")).");
        if (!string.IsNullOrEmpty(uri.Query))
            throw new InvalidOperationException("Todo:RedirectUri must not have a query string.");
    }
}
