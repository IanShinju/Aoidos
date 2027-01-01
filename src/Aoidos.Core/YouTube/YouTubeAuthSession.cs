using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aoidos.Core.Services;

namespace Aoidos.Core.YouTube;

public sealed class YouTubeAuthSession
{
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public string CookieHeader { get; set; } = string.Empty;
    public string UserAgent { get; set; } = DefaultUserAgent;
    public string? AccountName { get; set; }
    public string? AuthUserIndex { get; set; } = "0";
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.UtcNow;

    public bool IsValid => !string.IsNullOrWhiteSpace(CookieHeader) && (TryGetCookie("SAPISID", out _) || TryGetCookie("__Secure-3PAPISID", out _));

    public Dictionary<string, string> ParseCookies()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(CookieHeader))
            return map;

        foreach (var part in CookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var idx = part.IndexOf('=');
            if (idx <= 0)
                continue;

            var name = part[..idx].Trim();
            var value = part[(idx + 1)..].Trim();
            if (!string.IsNullOrEmpty(name))
                map[name] = value;
        }

        return map;
    }

    public bool TryGetCookie(string name, out string value)
    {
        var map = ParseCookies();
        return map.TryGetValue(name, out value!) && !string.IsNullOrEmpty(value);
    }

    /// <summary>
    /// Merges rotating Set-Cookie headers (e.g. __Secure-1PSIDTS / __Secure-3PSIDTS) from YouTube responses
    /// so the local session stays alive across launches.
    /// </summary>
    public bool MergeSetCookies(IEnumerable<string> setCookieHeaders)
    {
        var map = ParseCookies();
        var changed = false;

        foreach (var header in setCookieHeaders)
        {
            // Ignore explicit cookie deletions (Max-Age=0 / expires=1970) so failed checks never strip auth cookies
            if (header.Contains("Max-Age=0", StringComparison.OrdinalIgnoreCase) ||
                header.Contains("1970", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var firstSegment = header.Split(';', 2)[0].Trim();
            var eqIdx = firstSegment.IndexOf('=');
            if (eqIdx <= 0)
                continue;

            var name = firstSegment[..eqIdx].Trim();
            var val = firstSegment[(eqIdx + 1)..].Trim();
            if (string.IsNullOrEmpty(name) ||
                string.IsNullOrEmpty(val) ||
                val.Equals("deleted", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!map.TryGetValue(name, out var existing) || existing != val)
            {
                map[name] = val;
                changed = true;
            }
        }

        if (changed)
        {
            CookieHeader = string.Join("; ", map.Select(kv => $"{kv.Key}={kv.Value}"));
            SavedAt = DateTimeOffset.UtcNow;
        }

        return changed;
    }

    /// <summary>
    /// Computes full Google InnerTube SAPISIDHASH + SAPISID1PHASH + SAPISID3PHASH authorization header.
    /// </summary>
    public string? BuildAuthorizationHeader(string origin = "https://music.youtube.com")
    {
        var map = ParseCookies();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var parts = new List<string>(3);

        static string ComputeHash(long ts, string secret, string orig)
        {
            var bytes = SHA1.HashData(Encoding.UTF8.GetBytes($"{ts} {secret} {orig}"));
            return $"{ts}_{Convert.ToHexString(bytes).ToLowerInvariant()}";
        }

        if (map.TryGetValue("SAPISID", out var s0) && !string.IsNullOrEmpty(s0))
            parts.Add($"SAPISIDHASH {ComputeHash(timestamp, s0, origin)}");
        else if (map.TryGetValue("__Secure-3PAPISID", out var fallback) && !string.IsNullOrEmpty(fallback))
            parts.Add($"SAPISIDHASH {ComputeHash(timestamp, fallback, origin)}");

        if (map.TryGetValue("__Secure-1PAPISID", out var s1) && !string.IsNullOrEmpty(s1))
            parts.Add($"SAPISID1PHASH {ComputeHash(timestamp, s1, origin)}");

        if (map.TryGetValue("__Secure-3PAPISID", out var s3) && !string.IsNullOrEmpty(s3))
            parts.Add($"SAPISID3PHASH {ComputeHash(timestamp, s3, origin)}");

        return parts.Count > 0 ? string.Join(" ", parts) : null;
    }

    public static string ExtractCookieHeader(string rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return string.Empty;

        var trimmed = rawInput.Trim();
        var lines = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var clean = line.Trim().TrimEnd('\\').Trim();

            var cookieMarkerIdx = clean.IndexOf("cookie:", StringComparison.OrdinalIgnoreCase);
            if (cookieMarkerIdx >= 0)
            {
                var value = clean[(cookieMarkerIdx + "cookie:".Length)..].Trim().Trim('\'', '"', ' ', '^');
                if (value.Contains("SAPISID", StringComparison.OrdinalIgnoreCase))
                    return value;
            }

            if (clean.StartsWith("-b ", StringComparison.OrdinalIgnoreCase) ||
                clean.StartsWith("--cookie ", StringComparison.OrdinalIgnoreCase))
            {
                var spaceIdx = clean.IndexOf(' ');
                if (spaceIdx > 0)
                {
                    var value = clean[(spaceIdx + 1)..].Trim().Trim('\'', '"', '^');
                    if (value.Contains("SAPISID", StringComparison.OrdinalIgnoreCase))
                        return value;
                }
            }
        }

        return trimmed.Trim('\'', '"');
    }
}

public sealed class LocalSessionStore
{
    private static readonly object FileLock = new();
    private readonly string _filePath;

    public LocalSessionStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "ytmusic-session.dat");
    }

    public YouTubeAuthSession? Load()
    {
        lock (FileLock)
        {
            try
            {
                if (!File.Exists(_filePath))
                    return null;

                var bytes = File.ReadAllBytes(_filePath);
                var jsonBytes = UnprotectBytes(bytes);
                var session = JsonSerializer.Deserialize<YouTubeAuthSession>(jsonBytes);
                return session is { IsValid: true } ? session : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public void Save(YouTubeAuthSession session)
    {
        lock (FileLock)
        {
            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(session);
            var protectedBytes = ProtectBytes(jsonBytes);
            var tmpPath = _filePath + ".tmp";
            PrivateFile.Write(tmpPath, protectedBytes);
            File.Move(tmpPath, _filePath, overwrite: true);
        }
    }

    public void Clear()
    {
        lock (FileLock)
        {
            if (File.Exists(_filePath))
                File.Delete(_filePath);
        }
    }

    private static byte[] ProtectBytes(byte[] plain) =>
        OperatingSystem.IsWindows()
            ? ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser)
            : plain;

    private static byte[] UnprotectBytes(byte[] stored) =>
        OperatingSystem.IsWindows()
            ? ProtectedData.Unprotect(stored, null, DataProtectionScope.CurrentUser)
            : stored;
}
