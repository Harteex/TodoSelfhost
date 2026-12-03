using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TodoServer.Data;

namespace TodoServer.Auth;

public enum LoginStatus
{
    Success,
    InvalidCredentials,
    LockedOut,
}

public sealed record LoginResult(LoginStatus Status, User? User = null);

public sealed class UserService(TodoDbContext db, IOptions<ServerOptions> options, TimeProvider time)
{
    public const int MinPasswordLength = 10;

    private static readonly PasswordHasher<User> Hasher = new();

    // Verified against when the username doesn't exist, so both paths cost the same time.
    private static readonly Lazy<string> DummyHash =
        new(() => Hasher.HashPassword(null!, Convert.ToHexString(RandomNumberGenerator.GetBytes(16))));

    private readonly ServerOptions _opt = options.Value;

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public static string Normalize(string username) => username.Trim().ToLowerInvariant();

    public Task<User?> FindAsync(string username) =>
        db.Users.SingleOrDefaultAsync(u => u.Username == Normalize(username));

    public Task<List<User>> ListAsync() => db.Users.OrderBy(u => u.Username).ToListAsync();

    public async Task<User> CreateAsync(string username, string password, string givenName = "", string lastName = "")
    {
        var name = Normalize(username);
        if (name.Length == 0)
            throw new ArgumentException("Username must not be empty.");
        CheckPassword(password);
        if (await db.Users.AnyAsync(u => u.Username == name))
            throw new InvalidOperationException($"User '{name}' already exists.");

        var user = new User
        {
            UserId = await NewUserIdAsync(),
            Username = name,
            PasswordHash = "",
            GivenName = givenName,
            LastName = lastName,
            CreatedUtc = Now,
        };
        user.PasswordHash = Hasher.HashPassword(user, password);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    public async Task SetPasswordAsync(User user, string password)
    {
        CheckPassword(password);
        user.PasswordHash = Hasher.HashPassword(user, password);
        user.FailedLogins = 0;
        user.LockedUntilUtc = null;
        await db.SaveChangesAsync();
    }

    public async Task UnlockAsync(User user)
    {
        user.FailedLogins = 0;
        user.LockedUntilUtc = null;
        await db.SaveChangesAsync();
    }

    public async Task DeleteAsync(User user)
    {
        db.Users.Remove(user);
        await db.SaveChangesAsync();
    }

    // One password check at a time, across all users. Without it, parallel guesses all read
    // "not locked" before any of them counted its failure, so a burst got past the lockout.
    // Global rather than per user so unknown usernames queue the same way (no timing difference).
    // Only holds within one process: don't run the server as a web garden.
    private static readonly SemaphoreSlim LoginLock = new(1, 1);

    public async Task<LoginResult> VerifyLoginAsync(string username, string password)
    {
        await LoginLock.WaitAsync();
        try
        {
            return await VerifyLoginLockedAsync(username, password);
        }
        finally
        {
            LoginLock.Release();
        }
    }

    private async Task<LoginResult> VerifyLoginLockedAsync(string username, string password)
    {
        // Read inside the lock, so the lockout state includes every earlier attempt.
        var user = await FindAsync(username);
        if (user is null)
        {
            Hasher.VerifyHashedPassword(null!, DummyHash.Value, password);
            return new(LoginStatus.InvalidCredentials);
        }

        if (user.LockedUntilUtc is { } until && until > Now)
            return new(LoginStatus.LockedOut);

        var result = Hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
        {
            user.FailedLogins++;
            if (user.FailedLogins >= _opt.MaxFailedLogins)
            {
                user.LockedUntilUtc = Now + _opt.LockoutDuration;
                user.FailedLogins = 0;
            }
            await db.SaveChangesAsync();
            return new(user.LockedUntilUtc > Now ? LoginStatus.LockedOut : LoginStatus.InvalidCredentials);
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = Hasher.HashPassword(user, password);
        user.FailedLogins = 0;
        user.LockedUntilUtc = null;
        await db.SaveChangesAsync();
        return new(LoginStatus.Success, user);
    }

    private static void CheckPassword(string password)
    {
        if (password.Length < MinPasswordLength)
            throw new ArgumentException($"Password must be at least {MinPasswordLength} characters.");
    }

    private async Task<string> NewUserIdAsync()
    {
        while (true)
        {
            var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
            if (!await db.Users.AnyAsync(u => u.UserId == id))
                return id;
        }
    }
}
