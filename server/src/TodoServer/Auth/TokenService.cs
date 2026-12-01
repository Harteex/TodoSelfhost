using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TodoServer.Data;

namespace TodoServer.Auth;

/// <summary>
/// Issues and checks authorization codes, access tokens and refresh tokens.
/// All are 256-bit random opaque strings; only their SHA-256 hashes are stored.
/// </summary>
public sealed class TokenService(TodoDbContext db, IOptions<ServerOptions> options, TimeProvider time)
{
    private readonly ServerOptions _opt = options.Value;

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    internal static string NewSecret() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    internal static string Hash(string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    public async Task<string> CreateCodeAsync(User user, string clientId, string redirectUri)
    {
        var code = NewSecret();
        db.AuthCodes.Add(new AuthCode
        {
            CodeHash = Hash(code),
            UserPk = user.Id,
            ClientId = clientId,
            RedirectUri = redirectUri,
            ExpiresUtc = Now + _opt.AuthCodeLifetime,
        });
        await db.SaveChangesAsync();
        return code;
    }

    /// <summary>Single use: the code is deleted whether or not it turns out to be valid.</summary>
    public async Task<User?> RedeemCodeAsync(string code, string clientId, string redirectUri)
    {
        var row = await db.AuthCodes.Include(c => c.User).SingleOrDefaultAsync(c => c.CodeHash == Hash(code));
        if (row is null)
            return null;
        db.AuthCodes.Remove(row);
        await db.SaveChangesAsync();
        bool ok = row.ExpiresUtc > Now
                  && row.ClientId == clientId
                  && string.Equals(row.RedirectUri, redirectUri, StringComparison.OrdinalIgnoreCase);
        return ok ? row.User : null;
    }

    public async Task<(string AccessToken, string RefreshToken)> IssueTokensAsync(User user)
    {
        await CleanupAsync();
        var refresh = NewSecret();
        var refreshRow = new Token
        {
            TokenHash = Hash(refresh),
            Kind = TokenKind.Refresh,
            UserPk = user.Id,
            CreatedUtc = Now,
            ExpiresUtc = Now + _opt.RefreshTokenIdleLifetime,
        };
        db.Tokens.Add(refreshRow);
        await db.SaveChangesAsync();
        var access = await AddAccessTokenAsync(user.Id, refreshRow.Id);
        return (access, refresh);
    }

    /// <summary>Returns a new access token, or null if the refresh token is unknown or expired.
    /// The refresh token is not rotated; its idle expiry slides forward.</summary>
    public async Task<(User User, string AccessToken)?> RefreshAsync(string refreshToken)
    {
        var row = await db.Tokens.Include(t => t.User)
            .SingleOrDefaultAsync(t => t.TokenHash == Hash(refreshToken) && t.Kind == TokenKind.Refresh);
        if (row is null || row.ExpiresUtc <= Now)
            return null;
        row.LastUsedUtc = Now;
        row.ExpiresUtc = Now + _opt.RefreshTokenIdleLifetime;
        var access = await AddAccessTokenAsync(row.UserPk, row.Id);
        return (row.User!, access);
    }

    public async Task<User?> ValidateAccessTokenAsync(string accessToken)
    {
        var row = await db.Tokens.AsNoTracking().Include(t => t.User)
            .SingleOrDefaultAsync(t => t.TokenHash == Hash(accessToken) && t.Kind == TokenKind.Access);
        return row is not null && row.ExpiresUtc > Now ? row.User : null;
    }

    public async Task<int> RevokeAllAsync(int userPk) =>
        await db.Tokens.Where(t => t.UserPk == userPk).ExecuteDeleteAsync();

    private async Task<string> AddAccessTokenAsync(int userPk, int parentId)
    {
        var access = NewSecret();
        db.Tokens.Add(new Token
        {
            TokenHash = Hash(access),
            Kind = TokenKind.Access,
            UserPk = userPk,
            ParentId = parentId,
            CreatedUtc = Now,
            ExpiresUtc = Now + _opt.AccessTokenLifetime,
        });
        await db.SaveChangesAsync();
        return access;
    }

    private async Task CleanupAsync()
    {
        var now = Now;
        await db.AuthCodes.Where(c => c.ExpiresUtc <= now).ExecuteDeleteAsync();
        await db.Tokens.Where(t => t.ExpiresUtc <= now).ExecuteDeleteAsync();
    }
}
