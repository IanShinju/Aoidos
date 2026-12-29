using System.Text.Json;

namespace Aoidos.Core.Spotify;

/// <summary>
/// Collects, from the requests Spotify's own web page makes in the sign-in window, what the app needs to read the library.
/// The window belongs to whoever opened it: the Windows helper or a browser.
/// </summary>
public sealed class SpotifyWebCapture
{
    public const string LoginUrl = "https://accounts.spotify.com/login?continue=https%3A%2F%2Fopen.spotify.com%2F";
    public const string HomeUrl = "https://open.spotify.com/";
    public const string LikedSongsUrl = "https://open.spotify.com/collection/tracks";
    public const string SessionCookieName = "sp_dc";

    /// <summary>Script that reads the account name shown at the top of the page.</summary>
    public const string DisplayNameScript =
        "(function(){ var el = document.querySelector('[data-testid=\"user-widget-link\"]'); return el ? (el.getAttribute('aria-label') || el.getAttribute('title') || '') : ''; })()";

    private const int MaxBodyLength = 131_072;
    private const int MaxVariablesLength = 8192;

    private readonly object _lock = new();
    private readonly Dictionary<string, string> _hashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _variables = new(StringComparer.OrdinalIgnoreCase);
    private string? _accessToken;
    private string? _clientToken;
    private int _checks;
    private bool _visitedLikedSongs;

    public enum NextStep { Wait, Reload, OpenLikedSongs, Finish }

    public void Observe(string url, string? authorization, string? clientToken, string? body)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.Host.EndsWith(".spotify.com", StringComparison.OrdinalIgnoreCase))
            return;

        lock (_lock)
        {
            const string bearer = "Bearer ";
            if (authorization is not null && authorization.StartsWith(bearer, StringComparison.OrdinalIgnoreCase) && authorization.Length > bearer.Length + 30)
                _accessToken = authorization[bearer.Length..].Trim();

            if (clientToken is { Length: > 20 })
                _clientToken = clientToken.Trim();

            if (body is { Length: > 10 and < MaxBodyLength } && uri.AbsolutePath.Contains("/pathfinder/v2/query", StringComparison.OrdinalIgnoreCase))
                ReadQuery(body);
        }
    }

    /// <summary>
    /// Called about once a second while a signed-in Spotify page is on screen. The liked songs page is visited once
    /// because only there does Spotify send the query that reads them.
    /// </summary>
    public NextStep Check()
    {
        lock (_lock)
        {
            if (_accessToken is null || _clientToken is null)
                return ++_checks == 4 ? NextStep.Reload : NextStep.Wait;

            if (!_visitedLikedSongs)
            {
                if (!_hashes.ContainsKey("libraryV3") && _checks++ < 3)
                    return NextStep.Wait;

                _visitedLikedSongs = true;
                _checks = 0;
                return NextStep.OpenLikedSongs;
            }

            return _hashes.ContainsKey("fetchLibraryTracks") || _checks++ >= 7 ? NextStep.Finish : NextStep.Wait;
        }
    }

    public SpotifyAuthSession CreateSession(string? displayName, string userAgent)
    {
        lock (_lock)
        {
            return new SpotifyAuthSession
            {
                IsWebSession = true,
                AccessToken = _accessToken ?? string.Empty,
                ClientToken = _clientToken ?? string.Empty,
                UserAgent = userAgent,
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(55),
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? "Spotify" : displayName.Trim(),
                OperationHashes = new Dictionary<string, string>(_hashes, StringComparer.OrdinalIgnoreCase),
                OperationVariables = new Dictionary<string, string>(_variables, StringComparer.OrdinalIgnoreCase)
            };
        }
    }

    private void ReadQuery(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("operationName", out var nameEl) || nameEl.GetString() is not { Length: > 0 } name ||
                !root.TryGetProperty("extensions", out var extensions) ||
                !extensions.TryGetProperty("persistedQuery", out var query) ||
                !query.TryGetProperty("sha256Hash", out var hashEl) || hashEl.GetString() is not { Length: > 0 } hash)
            {
                return;
            }

            _hashes[name] = hash;
            if (root.TryGetProperty("variables", out var variables) && variables.GetRawText() is { Length: < MaxVariablesLength } text)
                _variables[name] = text;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not a query the app knows how to read
        }
    }
}
