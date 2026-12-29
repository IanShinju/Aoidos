using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;

namespace Aoidos.Core.Services;

/// <summary>
/// Original atmospheric synced lyrics for Phase 1 live testing.
/// Phase 4 connects directly to LRCLIB and YouTube Music timed lyrics.
/// </summary>
public sealed class MockLyricsProvider : ILyricsProvider
{
    private readonly Dictionary<string, IReadOnlyList<LyricLine>> _customLyrics = new()
    {
        ["trk-01"] =
        [
            new LyricLine(TimeSpan.FromSeconds(0), "♪  Introdução acústica", IsInstrumental: true),
            new LyricLine(TimeSpan.FromSeconds(5), "Sopra leve o vento sobre a janela aberta"),
            new LyricLine(TimeSpan.FromSeconds(11), "Sem pressa, sem peso, sem nenhuma porta certa"),
            new LyricLine(TimeSpan.FromSeconds(18), "Cada acorde encontra o próprio caminho no ar"),
            new LyricLine(TimeSpan.FromSeconds(25), "Como um canto antigo que aprendeu a flutuar"),
            new LyricLine(TimeSpan.FromSeconds(32), "Deixa a noite quieta guardar o que passou"),
            new LyricLine(TimeSpan.FromSeconds(39), "O silêncio também sabe quando a música chegou"),
            new LyricLine(TimeSpan.FromSeconds(46), "Vento de Éolo, leva o som pra longe daqui"),
            new LyricLine(TimeSpan.FromSeconds(53), "Livre como a brisa que atravessa o azul sem fim"),
            new LyricLine(TimeSpan.FromSeconds(62), "♪  Interlúdio de lira", IsInstrumental: true),
            new LyricLine(TimeSpan.FromSeconds(74), "Entre as linhas calmas o tempo desacelera"),
            new LyricLine(TimeSpan.FromSeconds(82), "Não há ruído fora, só o pulso que te espera"),
            new LyricLine(TimeSpan.FromSeconds(91), "Uma nota acende no escuro do horizonte"),
            new LyricLine(TimeSpan.FromSeconds(100), "E transforma a sala inteira numa ponte"),
            new LyricLine(TimeSpan.FromSeconds(112), "Vento de Éolo, leva o som pra longe daqui"),
            new LyricLine(TimeSpan.FromSeconds(124), "Livre como a brisa que atravessa o azul sem fim")
        ],
        ["trk-02"] =
        [
            new LyricLine(TimeSpan.FromSeconds(0), "♪  Sintetizador inicial", IsInstrumental: true),
            new LyricLine(TimeSpan.FromSeconds(6), "Luzes baixas cortam o vidro da cidade"),
            new LyricLine(TimeSpan.FromSeconds(13), "O horizonte de obsidiana guarda claridade"),
            new LyricLine(TimeSpan.FromSeconds(20), "Zero ruído, só o grave pulsando devagar"),
            new LyricLine(TimeSpan.FromSeconds(28), "Enquanto a madrugada inteira aprende a respirar"),
            new LyricLine(TimeSpan.FromSeconds(36), "Seguimos livres na frequência que ninguém vê"),
            new LyricLine(TimeSpan.FromSeconds(45), "Cada batida escreve um mapa pra você"),
            new LyricLine(TimeSpan.FromSeconds(56), "♪  Ponte eletrônica", IsInstrumental: true),
            new LyricLine(TimeSpan.FromSeconds(68), "Sem âncora no tempo, só ritmo e direção"),
            new LyricLine(TimeSpan.FromSeconds(78), "A noite inteira cabe dentro da canção")
        ]
    };

    public Task<LyricsResult?> GetLyricsAsync(Track track, TimeSpan duration, CancellationToken ct = default)
    {
        if (_customLyrics.TryGetValue(track.Id, out var lines))
        {
            return Task.FromResult<LyricsResult?>(new LyricsResult(track.Id, "LRCLIB · Sincronizado", true, lines));
        }

        // Generate clean, realistically timed synced lyrics for every other mock track
        var step = Math.Max(6, (int)(track.Duration.TotalSeconds / 14));
        IReadOnlyList<LyricLine> generated =
        [
            new LyricLine(TimeSpan.Zero, $"♪  {track.Title}", IsInstrumental: true),
            new LyricLine(TimeSpan.FromSeconds(step * 0.6), $"No começo da faixa o som abre espaço no ar"),
            new LyricLine(TimeSpan.FromSeconds(step * 1.4), $"{track.Artist} desenha o pulso devagar"),
            new LyricLine(TimeSpan.FromSeconds(step * 2.2), "Sem peso na tela, só a melodia a guiar"),
            new LyricLine(TimeSpan.FromSeconds(step * 3.1), "Cada verso acende enquanto o tempo passa"),
            new LyricLine(TimeSpan.FromSeconds(step * 4.0), "Deixa a música correr livre pela casa"),
            new LyricLine(TimeSpan.FromSeconds(step * 5.0), "♪  Instrumental", IsInstrumental: true),
            new LyricLine(TimeSpan.FromSeconds(step * 6.0), $"Ecoando de {track.Album} até o fim da noite"),
            new LyricLine(TimeSpan.FromSeconds(step * 7.0), "Clara como o vento, calma como o horizonte"),
            new LyricLine(TimeSpan.FromSeconds(step * 8.1), "Clique em qualquer linha para saltar até aqui"),
            new LyricLine(TimeSpan.FromSeconds(step * 9.2), "A letra sempre presente acompanhando o que ouvir"),
            new LyricLine(TimeSpan.FromSeconds(step * 10.4), "Quando a última nota enfim silenciar"),
            new LyricLine(TimeSpan.FromSeconds(step * 11.6), "A próxima da fila já está pronta pra tocar")
        ];

        return Task.FromResult<LyricsResult?>(new LyricsResult(track.Id, "YouTube Music · Sincronizado", true, generated));
    }
}
