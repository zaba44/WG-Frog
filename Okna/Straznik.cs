// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Procesy;

namespace FrogVXLAN.Okna;

internal enum Zdarzenie { Brak, NieUdaloSie, Zerwane, Polaczone, Wrocilo }

/// <summary>
/// Kiedy powiadomic o tunelu. Klopot zglaszamy raz: zerwanie po trzech sekundach, a tunel, ktory jeszcze ani razu nie dzialal, po pol minuty,
/// bo zaraz po zalogowaniu czesto nie ma internetu. Powrot zglaszamy tylko po zgloszonym klopocie. Wolane co sekunde.
/// </summary>
internal sealed class Straznik
{
    internal const int Zerwany = 3, OdPoczatku = 30;

    private bool _potwierdzony, _zgloszony;
    private int _zle;

    /// <param name="patrzy">Uzytkownik ma okno programu przed soba, wiec widzi, ze tunel nie wstal.</param>
    public Zdarzenie Ocen(Widok w, bool patrzy)
    {
        switch (w)
        {
            case Widok.Polaczony:
                Zdarzenie z = !_zgloszony ? Zdarzenie.Brak : _potwierdzony ? Zdarzenie.Wrocilo : Zdarzenie.Polaczone;
                (_potwierdzony, _zgloszony, _zle) = (true, false, 0);
                return z;
            case Widok.Rozlaczony or Widok.Rozlacza:
                (_potwierdzony, _zgloszony, _zle) = (false, false, 0);
                break;
            case Widok.Bezczynny or Widok.SamVxlan:
                _zle = 0;
                break;
            case Widok.NieOdpowiada or Widok.Zawieszony or Widok.Blad when !_zgloszony:
                if (++_zle < (_potwierdzony ? Zerwany : OdPoczatku) || !_potwierdzony && patrzy) break;
                _zgloszony = true;
                return _potwierdzony ? Zdarzenie.Zerwane : Zdarzenie.NieUdaloSie;
        }
        return Zdarzenie.Brak;
    }
}
