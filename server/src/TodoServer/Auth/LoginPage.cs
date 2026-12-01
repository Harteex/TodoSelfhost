using System.Net;

namespace TodoServer.Auth;

/// <summary>The HTML login form shown in the app's sign-in WebView.</summary>
internal static class LoginPage
{
    public sealed record Model(string ClientId, string RedirectUri, string State, string Username, string? Error);

    private static string E(string s) => WebUtility.HtmlEncode(s);

    public static string Render(Model m) => $$"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Sign in</title>
        <style>
          :root { color-scheme: light dark; --accent: #2564cf; }
          body { font-family: system-ui, sans-serif; margin: 0; padding: 32px 20px; background: Canvas; color: CanvasText; }
          main { max-width: 360px; margin: 0 auto; }
          h1 { font-size: 1.5rem; font-weight: 600; margin: 0 0 24px; }
          label { display: block; font-size: .9rem; margin: 16px 0 6px; }
          input[type=text], input[type=password] { width: 100%; box-sizing: border-box; font-size: 1rem;
            padding: 10px 12px; border: 1px solid GrayText; border-radius: 6px; background: Field; color: FieldText; }
          button { margin-top: 24px; width: 100%; font-size: 1rem; padding: 12px; border: 0; border-radius: 6px;
            background: var(--accent); color: #fff; font-weight: 600; }
          .error { margin: 0 0 8px; padding: 10px 12px; border-radius: 6px; background: #fde7e9; color: #a4262c; }
        </style>
        </head>
        <body>
        <main>
          <h1>Sign in to To Do</h1>
          {{(m.Error is null ? "" : $"<p class=\"error\" role=\"alert\">{E(m.Error)}</p>")}}
          <form method="post" action="oauth20_authorize.srf" autocomplete="on">
            <input type="hidden" name="client_id" value="{{E(m.ClientId)}}">
            <input type="hidden" name="redirect_uri" value="{{E(m.RedirectUri)}}">
            <input type="hidden" name="state" value="{{E(m.State)}}">
            <input type="hidden" name="response_type" value="code">
            <label for="username">Username</label>
            <input type="text" id="username" name="username" value="{{E(m.Username)}}"
                   autocapitalize="none" autocorrect="off" spellcheck="false" autocomplete="username" required>
            <label for="password">Password</label>
            <input type="password" id="password" name="password" autocomplete="current-password" required
                   {{(m.Username.Length > 0 ? "autofocus" : "")}}>
            <button type="submit">Sign in</button>
          </form>
        </main>
        </body>
        </html>
        """;

    public const string Redirecting = """
        <!doctype html><html><head><meta charset="utf-8"><title>Signing in</title></head>
        <body style="font-family:system-ui,sans-serif;padding:32px 20px">Signing in&hellip;</body></html>
        """;

    public static string ErrorPage(string message) => $"""
        <!doctype html><html><head><meta charset="utf-8"><title>Sign-in error</title></head>
        <body style="font-family:system-ui,sans-serif;padding:32px 20px"><p>{E(message)}</p></body></html>
        """;
}
