using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aoidos.Core.Spotify;

public sealed class SpotifyAuthSession
{
    public bool IsWebSession { get; set; }
    public string ClientId { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public string ClientToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public string SpDcCookie { get; set; } = string.Empty;
    public string UserAgent { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public string? DisplayName { get; set; }
    public Dictionary<string, string> OperationHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> OperationVariables { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool HasTokens =>
        !string.IsNullOrWhiteSpace(AccessToken) ||
        !string.IsNullOrWhiteSpace(SpDcCookie) ||
        (!string.IsNullOrWhiteSpace(RefreshToken) && !string.IsNullOrWhiteSpace(ClientId));

    public bool IsExpired =>
        string.IsNullOrWhiteSpace(AccessToken) ||
        DateTimeOffset.UtcNow >= ExpiresAtUtc.AddMinutes(-2);
}

/// <summary>
/// Persists Spotify session tokens encrypted at rest using Windows DPAPI (CurrentUser scope).
/// Stored in %LocalAppData%\Aoidos\spotify-session.dat — never committed or shared.
/// </summary>
public sealed class LocalSpotifySessionStore
{
    private readonly string _filePath;

    public LocalSpotifySessionStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "spotify-session.dat");
    }

    public SpotifyAuthSession? Load()
    {
        try
        {
            if (!File.Exists(_filePath))
                return null;

            var raw = File.ReadAllBytes(_filePath);
            var decrypted = OperatingSystem.IsWindows()
                ? ProtectedData.Unprotect(raw, null, DataProtectionScope.CurrentUser)
                : raw;

            var json = Encoding.UTF8.GetString(decrypted);
            return JsonSerializer.Deserialize<SpotifyAuthSession>(json);
        }
        catch
        {
            return null;
        }
    }

    public void Save(SpotifyAuthSession session)
    {
        try
        {
            var json = JsonSerializer.Serialize(session);
            var bytes = Encoding.UTF8.GetBytes(json);
            var protectedBytes = OperatingSystem.IsWindows()
                ? ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)
                : bytes;

            File.WriteAllBytes(_filePath, protectedBytes);
        }
        catch { }
    }

    public void Clear()
    {
        try
        {
            if (File.Exists(_filePath))
                File.Delete(_filePath);
        }
        catch { }
    }
}
