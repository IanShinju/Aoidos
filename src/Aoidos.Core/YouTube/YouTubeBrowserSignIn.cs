using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Aoidos.Core.Services;

namespace Aoidos.Core.YouTube;

/// <summary>YouTube sign-in through a browser window, which closes as soon as the account is connected.</summary>
public static class YouTubeBrowserSignIn
{
    private const string LoginUrl =
        "https://accounts.google.com/ServiceLogin?service=youtube&uilel=3&passive=true&continue=https%3A%2F%2Fmusic.youtube.com%2F&hl=pt-BR";

    /// <summary>Returns false if the user closed the window without signing in.</summary>
    public static async Task<bool> SignInAsync(string browserPath, CancellationToken ct = default)
    {
        await using var browser = await SignInBrowser.OpenAsync(browserPath, LoginUrl, ct).ConfigureAwait(false);
        if (browser is null)
            return false;

        try
        {
            var userAgent = await browser.GetUserAgentAsync(ct).ConfigureAwait(false);
            while (browser.IsOpen)
            {
                var session = new YouTubeAuthSession
                {
                    CookieHeader = BuildCookieHeader(await browser.GetCookiesAsync(ct).ConfigureAwait(false)),
                    UserAgent = userAgent.Length > 0 ? userAgent : YouTubeAuthSession.DefaultUserAgent,
                    SavedAt = DateTimeOffset.UtcNow
                };

                if (session.IsValid && await IsAcceptedAsync(session, ct).ConfigureAwait(false))
                {
                    new LocalSessionStore().Save(session);
                    return true;
                }

                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
        }
        catch (WebSocketException)
        {
            // The window was closed
        }
        return false;
    }

    /// <summary>Only the cookies a browser would send to YouTube Music. The rest of the Google account is left alone.</summary>
    private static string BuildCookieHeader(JsonArray cookies) => string.Join("; ", cookies
        .Where(c => c!["domain"]!.GetValue<string>() is ".youtube.com" or "music.youtube.com" or ".music.youtube.com")
        .Select(c => $"{c!["name"]}={c["value"]}"));

    private static async Task<bool> IsAcceptedAsync(YouTubeAuthSession session, CancellationToken ct)
    {
        using var client = new YtMusicInnerTubeClient(session, new LocalSessionStore());
        return (await client.VerifyAndConnectAsync(session, ct).ConfigureAwait(false)).Success;
    }
}
