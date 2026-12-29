using Aoidos.Core.Models;

namespace Aoidos.Core.Interfaces;

public interface ILyricsProvider
{
    /// <param name="duration">Of the audio being played, which may not be the one listed for the track.</param>
    /// <returns>Null when there are none, and no lines when the song is instrumental.</returns>
    /// <exception cref="HttpRequestException">The service did not answer.</exception>
    Task<LyricsResult?> GetLyricsAsync(Track track, TimeSpan duration, CancellationToken ct = default);
}
