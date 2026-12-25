using Aoidos.Core.Models;

namespace Aoidos.Core.Interfaces;

public interface ILyricsProvider
{
    Task<LyricsResult?> GetLyricsAsync(Track track, CancellationToken ct = default);
}
