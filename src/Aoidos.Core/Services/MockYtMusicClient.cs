using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;

namespace Aoidos.Core.Services;

/// <summary>
/// Curated offline catalog for Phase 1 UI/UX development and testing.
/// Phase 2 replaces this implementation with the real YouTube Music InnerTube client.
/// </summary>
public sealed class MockYtMusicClient : IYtMusicClient
{
    private readonly List<Track> _tracks;
    private readonly List<Playlist> _userPlaylists;
    private readonly List<Playlist> _recommendedPlaylists;
    private readonly List<Playlist> _personalMixes;

    public MockYtMusicClient()
    {
        _tracks =
        [
            new Track
            {
                Id = "trk-01",
                Title = "Vento de Éolo",
                Artist = "Lira & Bruma",
                Album = "Caderno do Mar Egeu",
                Duration = TimeSpan.FromSeconds(224),
                PlayCount = 148,
                IsLiked = true,
                MoodTag = "Relaxar",
                AccentHex = "#E8A855",
                CoverStartHex = "#3D2914",
                CoverEndHex = "#141019",
                Monogram = "VÉ",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-02",
                Title = "Horizonte de Obsidiana",
                Artist = "Kaelen Vex",
                Album = "Nocturne 09",
                Duration = TimeSpan.FromSeconds(248),
                PlayCount = 132,
                IsLiked = true,
                MoodTag = "Noite",
                AccentHex = "#7A9CF5",
                CoverStartHex = "#162447",
                CoverEndHex = "#0C0F1D",
                Monogram = "HO",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-03",
                Title = "Silêncio em Movimento",
                Artist = "Nora Solis",
                Album = "Arquitetura do Som",
                Duration = TimeSpan.FromSeconds(196),
                PlayCount = 119,
                IsLiked = true,
                MoodTag = "Foco",
                AccentHex = "#52C9A2",
                CoverStartHex = "#11362D",
                CoverEndHex = "#0E151B",
                Monogram = "SM",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-04",
                Title = "Pulso Solar",
                Artist = "Aether Drive",
                Album = "Velocidade Livre",
                Duration = TimeSpan.FromSeconds(212),
                PlayCount = 104,
                IsLiked = false,
                MoodTag = "Energia",
                AccentHex = "#F07A5B",
                CoverStartHex = "#4A1E1A",
                CoverEndHex = "#16111B",
                Monogram = "PS",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-05",
                Title = "Cordas de Bronze",
                Artist = "Orfeu Moderno",
                Album = "Ecos da Estrada",
                Duration = TimeSpan.FromSeconds(235),
                PlayCount = 97,
                IsLiked = true,
                MoodTag = "Relaxar",
                AccentHex = "#D89A58",
                CoverStartHex = "#3E261A",
                CoverEndHex = "#121218",
                Monogram = "CB",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-06",
                Title = "Chuva Sobre o Asfalto",
                Artist = "Milo K.",
                Album = "Estação 23:00",
                Duration = TimeSpan.FromSeconds(184),
                PlayCount = 91,
                IsLiked = true,
                MoodTag = "Foco",
                AccentHex = "#6CB8E6",
                CoverStartHex = "#163042",
                CoverEndHex = "#0E121A",
                Monogram = "CA",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-07",
                Title = "Farol das Estrelas",
                Artist = "Syrinx Collective",
                Album = "Cartas Sem Destino",
                Duration = TimeSpan.FromSeconds(261),
                PlayCount = 86,
                IsLiked = false,
                MoodTag = "Noite",
                AccentHex = "#A78BFA",
                CoverStartHex = "#2A1B4E",
                CoverEndHex = "#0F101B",
                Monogram = "FE",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-08",
                Title = "Céu Aberto",
                Artist = "Clara & Vento",
                Album = "Manhã Clara",
                Duration = TimeSpan.FromSeconds(205),
                PlayCount = 79,
                IsLiked = true,
                MoodTag = "Relaxar",
                AccentHex = "#F2C166",
                CoverStartHex = "#423318",
                CoverEndHex = "#14151C",
                Monogram = "CÁ",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-09",
                Title = "Frequência Zero",
                Artist = "Monolith Lab",
                Album = "Deep Compile",
                Duration = TimeSpan.FromSeconds(242),
                PlayCount = 74,
                IsLiked = false,
                MoodTag = "Foco",
                AccentHex = "#4CC38A",
                CoverStartHex = "#123828",
                CoverEndHex = "#0C1116",
                Monogram = "FZ",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-10",
                Title = "Neon na Madrugada",
                Artist = "Vespera 84",
                Album = "Rotas Paralelas",
                Duration = TimeSpan.FromSeconds(219),
                PlayCount = 68,
                IsLiked = true,
                MoodTag = "Energia",
                AccentHex = "#F06A9B",
                CoverStartHex = "#471732",
                CoverEndHex = "#13101D",
                Monogram = "NM",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-11",
                Title = "Maré Tranquila",
                Artist = "Helena Prado",
                Album = "Acústico em Casa",
                Duration = TimeSpan.FromSeconds(192),
                PlayCount = 63,
                IsLiked = false,
                MoodTag = "Relaxar",
                AccentHex = "#5CC8D7",
                CoverStartHex = "#153642",
                CoverEndHex = "#0F131A",
                Monogram = "MT",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-12",
                Title = "Ignição",
                Artist = "Aether Drive",
                Album = "Velocidade Livre",
                Duration = TimeSpan.FromSeconds(198),
                PlayCount = 58,
                IsLiked = true,
                MoodTag = "Energia",
                AccentHex = "#F59E42",
                CoverStartHex = "#4C2912",
                CoverEndHex = "#151218",
                Monogram = "IG",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-13",
                Title = "Jardim de Vidro",
                Artist = "Nora Solis",
                Album = "Arquitetura do Som",
                Duration = TimeSpan.FromSeconds(229),
                PlayCount = 52,
                IsLiked = false,
                MoodTag = "Foco",
                AccentHex = "#7DD3C0",
                CoverStartHex = "#183836",
                CoverEndHex = "#0E1318",
                Monogram = "JV",
                QualityLabel = "Opus 256k"
            },
            new Track
            {
                Id = "trk-14",
                Title = "Último Trem das 02h",
                Artist = "Kaelen Vex",
                Album = "Nocturne 09",
                Duration = TimeSpan.FromSeconds(254),
                PlayCount = 47,
                IsLiked = false,
                MoodTag = "Noite",
                AccentHex = "#8D9BF0",
                CoverStartHex = "#1F2248",
                CoverEndHex = "#0C0E18",
                Monogram = "UT",
                QualityLabel = "Opus 256k"
            }
        ];

        _userPlaylists =
        [
            new Playlist
            {
                Id = "pl-liked",
                Title = "Músicas Curtidas",
                Subtitle = "Suas favoritas sincronizadas",
                Description = "Todas as músicas que você marcou com coração na sua conta.",
                Category = "Biblioteca",
                Tracks = _tracks.Where(t => t.IsLiked).ToList(),
                IsLikedCollection = true,
                AccentHex = "#F06A7B",
                CoverStartHex = "#5A1F33",
                CoverEndHex = "#1A121C",
                Monogram = "♥"
            },
            new Playlist
            {
                Id = "pl-focus",
                Title = "Foco Noturno",
                Subtitle = "Instrumental & ambient limpo",
                Description = "Batidas sutis, texturas analógicas e zero distração para programar ou estudar.",
                Category = "Suas playlists",
                Tracks = [_tracks[2], _tracks[5], _tracks[8], _tracks[12], _tracks[1], _tracks[6]],
                AccentHex = "#52C9A2",
                CoverStartHex = "#123A30",
                CoverEndHex = "#0E141C",
                Monogram = "FN"
            },
            new Playlist
            {
                Id = "pl-synth",
                Title = "Rotas Synthwave",
                Subtitle = "Noite, neon e energia",
                Description = "Sintetizadores quentes e graves pulsantes para atravessar a madrugada.",
                Category = "Suas playlists",
                Tracks = [_tracks[1], _tracks[3], _tracks[9], _tracks[11], _tracks[13]],
                AccentHex = "#A78BFA",
                CoverStartHex = "#341B59",
                CoverEndHex = "#11101E",
                Monogram = "RS"
            },
            new Playlist
            {
                Id = "pl-acoustic",
                Title = "Acústico Livre",
                Subtitle = "Cordas, voz e calma",
                Description = "Canções leves com violão, piano e respiro para desacelerar.",
                Category = "Suas playlists",
                Tracks = [_tracks[0], _tracks[4], _tracks[7], _tracks[10]],
                AccentHex = "#E8A855",
                CoverStartHex = "#462E15",
                CoverEndHex = "#15121A",
                Monogram = "AL"
            },
            new Playlist
            {
                Id = "pl-drive",
                Title = "Energia & Drive",
                Subtitle = "Ritmo alto sem pausa",
                Description = "Seleção direta para treino, jogo competitivo e momentos de pico.",
                Category = "Suas playlists",
                Tracks = [_tracks[3], _tracks[9], _tracks[11], _tracks[1], _tracks[6]],
                AccentHex = "#F07A5B",
                CoverStartHex = "#52211B",
                CoverEndHex = "#161119",
                Monogram = "ED"
            }
        ];

        _recommendedPlaylists =
        [
            new Playlist
            {
                Id = "rec-01",
                Title = "Descoberta da Semana",
                Subtitle = "Baseado no seu histórico recente",
                Description = "Novos artistas e faixas escolhidas conforme o que você mais ouviu.",
                Category = "Recomendada",
                Tracks = [_tracks[0], _tracks[2], _tracks[6], _tracks[7], _tracks[12], _tracks[13]],
                AccentHex = "#E8A855",
                CoverStartHex = "#4A3217",
                CoverEndHex = "#13131B",
                Monogram = "DS"
            },
            new Playlist
            {
                Id = "rec-02",
                Title = "Noite em Obsidiana",
                Subtitle = "Kaelen Vex, Syrinx Collective e mais",
                Description = "Atmosfera noturna minimalista para fones de ouvido.",
                Category = "Recomendada",
                Tracks = [_tracks[1], _tracks[6], _tracks[13], _tracks[5], _tracks[2]],
                AccentHex = "#7A9CF5",
                CoverStartHex = "#1B2952",
                CoverEndHex = "#0D101B",
                Monogram = "NO"
            },
            new Playlist
            {
                Id = "rec-03",
                Title = "Código & Café",
                Subtitle = "Fluxo contínuo sem dispersão",
                Description = "Músicas equilibradas para horas seguidas de criação no PC.",
                Category = "Recomendada",
                Tracks = [_tracks[2], _tracks[5], _tracks[8], _tracks[12], _tracks[10]],
                AccentHex = "#4CC38A",
                CoverStartHex = "#143B2E",
                CoverEndHex = "#0D1318",
                Monogram = "CC"
            },
            new Playlist
            {
                Id = "rec-04",
                Title = "Canto dos Aoidos",
                Subtitle = "Acústico autoral & folk contemporâneo",
                Description = "Melodias orgânicas centradas em voz, letra e liberdade.",
                Category = "Recomendada",
                Tracks = [_tracks[0], _tracks[4], _tracks[7], _tracks[10], _tracks[5]],
                AccentHex = "#D89A58",
                CoverStartHex = "#452919",
                CoverEndHex = "#131218",
                Monogram = "CA"
            },
            new Playlist
            {
                Id = "rec-05",
                Title = "Pulso Eletrônico",
                Subtitle = "Aether Drive, Vespera 84 e mais",
                Description = "Energia limpa com graves firmes e vocais etéreos.",
                Category = "Recomendada",
                Tracks = [_tracks[3], _tracks[9], _tracks[11], _tracks[1], _tracks[8]],
                AccentHex = "#F06A9B",
                CoverStartHex = "#4F1B37",
                CoverEndHex = "#14101D",
                Monogram = "PE"
            }
        ];

        _personalMixes =
        [
            new Playlist
            {
                Id = "mix-01",
                Title = "Meu Supermix",
                Subtitle = "Lira & Bruma, Kaelen Vex, Nora Solis...",
                Description = "Uma mistura dinâmica das faixas que definem o seu momento atual.",
                Category = "Mix",
                Tracks = [_tracks[0], _tracks[1], _tracks[2], _tracks[3], _tracks[4], _tracks[5], _tracks[7], _tracks[9]],
                AccentHex = "#E8A855",
                CoverStartHex = "#4B2E18",
                CoverEndHex = "#181426",
                Monogram = "MX"
            },
            new Playlist
            {
                Id = "mix-02",
                Title = "Mix de Foco Profundo",
                Subtitle = "Nora Solis, Monolith Lab, Milo K.",
                Description = "Texturas serenas e constantes para manter a mente no fluxo.",
                Category = "Mix",
                Tracks = [_tracks[2], _tracks[5], _tracks[8], _tracks[12]],
                AccentHex = "#52C9A2",
                CoverStartHex = "#133B34",
                CoverEndHex = "#0D1520",
                Monogram = "MF"
            },
            new Playlist
            {
                Id = "mix-03",
                Title = "Replay Recente",
                Subtitle = "As que não saíram do repeat",
                Description = "Suas músicas mais repetidas nas últimas semanas.",
                Category = "Mix",
                Tracks = _tracks.OrderByDescending(t => t.PlayCount).Take(6).ToList(),
                AccentHex = "#F07A5B",
                CoverStartHex = "#4D2220",
                CoverEndHex = "#13131E",
                Monogram = "RR"
            },
            new Playlist
            {
                Id = "mix-04",
                Title = "Mix Descoberta Noturna",
                Subtitle = "Syrinx Collective, Kaelen Vex",
                Description = "Sons suaves e profundos feitos para o fim do dia.",
                Category = "Mix",
                Tracks = [_tracks[6], _tracks[13], _tracks[1], _tracks[10], _tracks[0]],
                AccentHex = "#A78BFA",
                CoverStartHex = "#2C1D54",
                CoverEndHex = "#0E111E",
                Monogram = "DN"
            }
        ];
    }

    public Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default)
    {
        var hasMood = !string.IsNullOrWhiteSpace(moodFilter) &&
                      !moodFilter.Equals("Tudo", StringComparison.OrdinalIgnoreCase);

        var filteredTracks = hasMood
            ? _tracks.Where(t => t.MoodTag.Equals(moodFilter, StringComparison.OrdinalIgnoreCase)).ToList()
            : _tracks;

        var quickPicks = filteredTracks.Take(8).ToList();
        var topTracks = filteredTracks.OrderByDescending(t => t.PlayCount).Take(5).ToList();

        var recPlaylists = hasMood
            ? _recommendedPlaylists.Where(p => p.Tracks.Any(t => t.MoodTag.Equals(moodFilter, StringComparison.OrdinalIgnoreCase))).ToList()
            : _recommendedPlaylists;

        var mixes = hasMood
            ? _personalMixes.Where(p => p.Tracks.Any(t => t.MoodTag.Equals(moodFilter, StringComparison.OrdinalIgnoreCase))).ToList()
            : _personalMixes;

        IReadOnlyList<HomeSection> sections =
        [
            new HomeSection
            {
                Id = "quick-picks",
                Title = "Ouvir novamente",
                Subtitle = hasMood ? $"Seleção rápida · {moodFilter}" : "Suas escolhas rápidas para dar o play",
                Layout = HomeSectionLayout.QuickPicksGrid,
                Tracks = quickPicks
            },
            new HomeSection
            {
                Id = "recommended-playlists",
                Title = "Playlists recomendadas",
                Subtitle = "Curadoria alinhada ao que você escuta",
                Layout = HomeSectionLayout.PlaylistCarousel,
                Playlists = recPlaylists
            },
            new HomeSection
            {
                Id = "most-played",
                Title = "Mais ouvidas",
                Subtitle = "As faixas com mais reproduções na sua conta",
                Layout = HomeSectionLayout.RankedTrackList,
                Tracks = topTracks
            },
            new HomeSection
            {
                Id = "personal-mixes",
                Title = "Mixes para você",
                Subtitle = "Atualizados continuamente",
                Layout = HomeSectionLayout.PersonalMixes,
                Playlists = mixes
            }
        ];

        return Task.FromResult(sections);
    }

    public Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default)
    {
        // Keep the liked playlist dynamic as likes change.
        var updated = _userPlaylists.Select(p => p.IsLikedCollection
            ? new Playlist
            {
                Id = p.Id,
                Title = p.Title,
                Subtitle = p.Subtitle,
                Description = p.Description,
                Category = p.Category,
                Tracks = _tracks.Where(t => t.IsLiked).ToList(),
                IsLikedCollection = true,
                AccentHex = p.AccentHex,
                CoverStartHex = p.CoverStartHex,
                CoverEndHex = p.CoverEndHex,
                Monogram = p.Monogram
            }
            : p).ToList();

        return Task.FromResult<IReadOnlyList<Playlist>>(updated);
    }

    public async Task<Playlist?> GetPlaylistByIdAsync(string playlistId, CancellationToken ct = default)
    {
        var userPlaylists = await GetUserPlaylistsAsync(ct);
        return userPlaylists
            .Concat(_recommendedPlaylists)
            .Concat(_personalMixes)
            .FirstOrDefault(p => p.Id.Equals(playlistId, StringComparison.OrdinalIgnoreCase));
    }

    public Task<IReadOnlyList<Track>> GetMostPlayedAsync(CancellationToken ct = default)
    {
        IReadOnlyList<Track> ranked = _tracks.OrderByDescending(t => t.PlayCount).ToList();
        return Task.FromResult(ranked);
    }

    public Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken ct = default)
    {
        IReadOnlyList<Track> liked = _tracks.Where(t => t.IsLiked).ToList();
        return Task.FromResult(liked);
    }

    public Task<IReadOnlyList<Track>> GetHistoryTracksAsync(CancellationToken ct = default)
    {
        IReadOnlyList<Track> history = [_tracks[0], _tracks[1], _tracks[2], _tracks[5], _tracks[4], _tracks[9], _tracks[7], _tracks[3]];
        return Task.FromResult(history);
    }

    public Task<SearchResult> SearchAsync(string query, CancellationToken ct = default)
    {
        var q = query.Trim();
        if (string.IsNullOrEmpty(q))
        {
            return Task.FromResult(new SearchResult(q, null, Array.Empty<Track>(), Array.Empty<Playlist>()));
        }

        var matchingTracks = _tracks
            .Where(t =>
                t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Album.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.MoodTag.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(t => t.PlayCount)
            .ToList();

        var allPlaylists = _userPlaylists.Concat(_recommendedPlaylists).Concat(_personalMixes);
        var matchingPlaylists = allPlaylists
            .Where(p =>
                p.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Description.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var result = new SearchResult(
            q,
            matchingTracks.FirstOrDefault(),
            matchingTracks,
            matchingPlaylists);

        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<Track>> GetUpNextRadioAsync(Track seedTrack, CancellationToken ct = default)
    {
        IReadOnlyList<Track> radio = _tracks
            .Where(t => t.Id != seedTrack.Id)
            .OrderByDescending(t => t.MoodTag == seedTrack.MoodTag)
            .ThenBy(_ => Random.Shared.Next())
            .Take(10)
            .ToList();
        return Task.FromResult(radio);
    }

    public Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default)
    {
        var track = _tracks.FirstOrDefault(t => t.Id == trackId);
        if (track is null)
            return Task.FromResult(false);

        track.IsLiked = !track.IsLiked;
        return Task.FromResult(track.IsLiked);
    }
}
