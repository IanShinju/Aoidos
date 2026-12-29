using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Aoidos.Core.Services;

namespace Aoidos.Core.Spotify;

/// <summary>Spotify sign-in through a browser window, which closes as soon as the library can be read.</summary>
public static class SpotifyBrowserSignIn
{
    /// <summary>Returns false if the user closed the window without signing in.</summary>
    public static async Task<bool> SignInAsync(string browserPath, CancellationToken ct = default)
    {
        await using var browser = await SignInBrowser.OpenAsync(browserPath, "about:blank", ct).ConfigureAwait(false);
        if (browser is null)
            return false;

        try
        {
            // Listening has to start before the first Spotify page opens
            var capture = new SpotifyWebCapture();
            browser.EventReceived += (method, data) => Observe(capture, method, data);
            var page = await browser.AttachToPageAsync(ct).ConfigureAwait(false);
            if (page is null)
                return false;

            Task<JsonNode?> OpenAsync(string url) => browser.SendAsync("Page.navigate", new { url }, page, ct);

            await browser.SendAsync("Network.enable", new { maxPostDataSize = 131_072 }, page, ct).ConfigureAwait(false);
            await OpenAsync(SpotifyWebCapture.LoginUrl).ConfigureAwait(false);

            while (browser.IsOpen)
            {
                await Task.Delay(900, ct).ConfigureAwait(false);
                if (!await IsSignedInAsync(browser, page, ct).ConfigureAwait(false))
                    continue;

                switch (capture.Check())
                {
                    case SpotifyWebCapture.NextStep.Reload:
                        await OpenAsync(SpotifyWebCapture.HomeUrl).ConfigureAwait(false);
                        break;

                    case SpotifyWebCapture.NextStep.OpenLikedSongs:
                        await OpenAsync(SpotifyWebCapture.LikedSongsUrl).ConfigureAwait(false);
                        break;

                    case SpotifyWebCapture.NextStep.Finish:
                        var name = await EvaluateAsync(browser, page, SpotifyWebCapture.DisplayNameScript, ct).ConfigureAwait(false);
                        var userAgent = await browser.GetUserAgentAsync(ct).ConfigureAwait(false);
                        new LocalSpotifySessionStore().Save(capture.CreateSession(name, userAgent));
                        return true;
                }
            }
        }
        catch (WebSocketException)
        {
            // The window was closed
        }
        return false;
    }

    /// <summary>Spotify's page also works for visitors, with codes of its own that cannot read a library, so those must not be taken.</summary>
    private static async Task<bool> IsSignedInAsync(SignInBrowser browser, string page, CancellationToken ct)
    {
        var url = await EvaluateAsync(browser, page, "location.href", ct).ConfigureAwait(false);
        if (url?.StartsWith(SpotifyWebCapture.HomeUrl, StringComparison.OrdinalIgnoreCase) != true)
            return false;

        var cookies = await browser.GetCookiesAsync(ct).ConfigureAwait(false);
        return cookies.Any(c => c!["name"]!.GetValue<string>() == SpotifyWebCapture.SessionCookieName &&
                                c["domain"]!.GetValue<string>().EndsWith("spotify.com", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<string?> EvaluateAsync(SignInBrowser browser, string page, string expression, CancellationToken ct)
    {
        var answer = await browser.SendAsync("Runtime.evaluate", new { expression, returnByValue = true }, page, ct).ConfigureAwait(false);
        return answer?["result"]?["value"]?.ToString();
    }

    private static void Observe(SpotifyWebCapture capture, string method, JsonNode data)
    {
        if (method != "Network.requestWillBeSent" || data["request"] is not { } request || request["headers"] is not JsonObject headers)
            return;

        string? Header(string name) => headers.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value?.ToString();
        capture.Observe(request["url"]?.ToString() ?? string.Empty, Header("authorization"), Header("client-token"), request["postData"]?.ToString());
    }
}
