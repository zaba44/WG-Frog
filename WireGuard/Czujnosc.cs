// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
namespace FrogVXLAN.WireGuard;

/// <summary>
/// Wykrywa serwer, ktory przestal odpowiadac, osobno dla kazdego wezla. Druga strona potwierdza kazde dane najpozniej po 10 s pustym
/// pakietem, a po 15 s bez niego WireGuard sam uzgadnia klucze od nowa. Dluzsza cisza znaczy, ze nikt nie odpowiada.
/// Same puste pakiety (keepalive) nie wymagaja odpowiedzi, wiec bez ruchu nie wiadomo nic i niczego nie zglaszamy.
/// </summary>
public sealed class Czujnosc
{
    /// <summary>15 s do nowego uzgodnienia, 5 s do jego powtorki, gdy pierwszy pakiet zginal, i chwila na odpowiedz.</summary>
    internal const long Granica = 22_000;

    /// <summary>Po przebudzeniu komputera siec wraca po kilku sekundach.</summary>
    internal const long PoPrzebudzeniu = 15_000;
    private const long Przerwa = 5_000;

    /// <summary>Licznik podaje same bajty. Pusty pakiet ma 32, a w jednym odczycie moga byc dwa. Prawdziwe dane bez odpowiedzi i tak po 15 s daja uzgodnienie, 148.</summary>
    private const long Puste = 64;

    private sealed class Slad
    {
        public long Wyslane, Odebrane;
        public long? Czeka, BezDrogi;
        public bool Milczy;
    }

    private readonly Dictionary<string, Slad> _slady = [];
    private long _ostatnio, _spokojDo;

    /// <summary>Wolane co sekunde.</summary>
    /// <param name="bezDrogi">Windows nie ma jak wyslac pakietu do serwera, np. bez internetu. Licznik wtedy stoi, a odpowiedzi nie bedzie.</param>
    public void Dodaj(IEnumerable<StanWezla> wezly, long teraz, Func<StanWezla, bool>? bezDrogi = null)
    {
        bool obudzony = _ostatnio != 0 && teraz - _ostatnio > Przerwa;
        _ostatnio = teraz;
        if (obudzony) _spokojDo = teraz + PoPrzebudzeniu;
        foreach (StanWezla w in wezly)
        {
            if (!_slady.TryGetValue(w.Klucz, out Slad? s)) _slady[w.Klucz] = s = new Slad();
            long wyszlo = w.Wyslane - s.Wyslane, przyszlo = w.Odebrane - s.Odebrane;
            (s.Wyslane, s.Odebrane) = (w.Wyslane, w.Odebrane);
            if (przyszlo != 0 || wyszlo < 0) (s.Czeka, s.BezDrogi, s.Milczy) = (null, null, false);   // odpowiedz albo licznik od zera
            else if (!s.Milczy && teraz < _spokojDo) s.Czeka = s.BezDrogi = null;
            else if (!s.Milczy)
            {
                if (wyszlo > Puste) s.Czeka ??= teraz;
                s.BezDrogi = bezDrogi?.Invoke(w) == true ? s.BezDrogi ?? teraz : null;   // chwilowa przerwa bez ruchu niczego nie znaczy
                if (s.Czeka is { } c && teraz - c >= Granica || s.BezDrogi is { } b && teraz - b >= Granica) (s.Milczy, s.Czeka) = (true, Math.Min(s.Czeka ?? long.MaxValue, s.BezDrogi ?? long.MaxValue));
            }
        }
    }

    /// <summary>Od ilu sekund wezel milczy. Null = odpowiada albo nic do niego nie wysylamy.</summary>
    public long? Milczy(string klucz) => _slady.TryGetValue(klucz, out Slad? s) && s is { Milczy: true, Czeka: { } c } ? (_ostatnio - c) / 1000 : null;
}
