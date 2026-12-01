using System.Text;
using TodoServer.Auth;

namespace TodoServer.Cli;

/// <summary>
/// User management, run as: TodoServer user &lt;command&gt; ...
/// Passwords are prompted for (never passed as arguments, so they don't end up in shell history).
/// </summary>
internal static class AdminCli
{
    public const string Usage = """
        Usage:
          TodoServer user add <username> [<given name> [<last name>]]
          TodoServer user passwd <username>
          TodoServer user list
          TodoServer user unlock <username>
          TodoServer user revoke <username>     (sign out all devices)
          TodoServer user delete <username>
        """;

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        using var scope = services.CreateScope();
        try
        {
            var users = scope.ServiceProvider.GetRequiredService<UserService>();
            var tokens = scope.ServiceProvider.GetRequiredService<TokenService>();
            switch (args)
            {
                case ["add", var name, ..]:
                {
                    var given = args.Length > 2 ? args[2] : "";
                    var last = args.Length > 3 ? string.Join(' ', args[3..]) : "";
                    var password = ReadNewPassword();
                    var u = await users.CreateAsync(name, password, given, last);
                    Console.WriteLine($"Created {u.Username} (user id {u.UserId}).");
                    return 0;
                }
                case ["passwd", var name]:
                {
                    var u = await Require(users, name);
                    await users.SetPasswordAsync(u, ReadNewPassword());
                    Console.WriteLine($"Password changed for {u.Username}. Existing sessions stay signed in; use 'revoke' to sign them out.");
                    return 0;
                }
                case ["list"]:
                    foreach (var u in await users.ListAsync())
                    {
                        var locked = u.LockedUntilUtc > DateTime.UtcNow ? $"  LOCKED until {u.LockedUntilUtc:u}" : "";
                        Console.WriteLine($"{u.Username,-30} {u.UserId}  {u.GivenName} {u.LastName}{locked}");
                    }
                    return 0;
                case ["unlock", var name]:
                    await users.UnlockAsync(await Require(users, name));
                    Console.WriteLine("Unlocked.");
                    return 0;
                case ["revoke", var name]:
                {
                    var n = await tokens.RevokeAllAsync((await Require(users, name)).Id);
                    Console.WriteLine($"Revoked {n} token(s).");
                    return 0;
                }
                case ["delete", var name]:
                    await users.DeleteAsync(await Require(users, name));
                    Console.WriteLine("Deleted.");
                    return 0;
                default:
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Error: {e.Message}");
            return 1;
        }
    }

    private static async Task<Data.User> Require(UserService users, string name) =>
        await users.FindAsync(name) ?? throw new InvalidOperationException($"No user '{name}'.");

    private static string ReadNewPassword()
    {
        var first = ReadSecret("Password: ");
        if (first.Length < UserService.MinPasswordLength)
            throw new ArgumentException($"Password must be at least {UserService.MinPasswordLength} characters.");
        if (ReadSecret("Repeat password: ") != first)
            throw new ArgumentException("Passwords don't match.");
        return first;
    }

    private static string ReadSecret(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected)
            return Console.ReadLine() ?? "";

        var sb = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
                break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (sb.Length > 0)
                    sb.Length--;
            }
            else if (!char.IsControl(key.KeyChar))
            {
                sb.Append(key.KeyChar);
            }
        }
        Console.WriteLine();
        return sb.ToString();
    }
}
