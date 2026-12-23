// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
namespace FrogVXLAN.Procesy;

/// <summary>Predkosc i historia ruchu z ostatniej minuty, liczone z bajtow podawanych co sekunde przez proces tunelu.</summary>
public sealed class Pomiar
{
    public const int Ile = 60;

    private readonly Queue<(double Odbior, double Wysylanie)?> _probki = new();
    private StanTunelu? _ostatni;
    private long _czas;

    /// <summary>Przerwa w pomiarze to null, nie zero.</summary>
    public IReadOnlyCollection<(double Odbior, double Wysylanie)?> Probki => _probki;
    public (double Odbior, double Wysylanie) Teraz { get; private set; }

    /// <summary>Kiedy ostatnio przybylo bajtow (Environment.TickCount64), 0 = wcale.</summary>
    public long OstatniOdbior { get; private set; }
    public long OstatnieWyslanie { get; private set; }

    public void Wyczysc()
    {
        _probki.Clear();
        _ostatni = null;
        Teraz = default;
        OstatniOdbior = OstatnieWyslanie = 0;
    }

    public void Dodaj(StanTunelu? s, long teraz)
    {
        if (s == null || ReferenceEquals(s, _ostatni))
        {
            // Dwa zegary co sekunde potrafia sie minac, wiec brak nowego meldunku to przerwa dopiero po chwili.
            if (_ostatni == null || teraz - _czas < 2500) return;
            Teraz = default;
            Wstaw(null);
            return;
        }
        if (_ostatni is { } p && s.Odebrane >= p.Odebrane && s.Wyslane >= p.Wyslane)
        {
            double t = Math.Max(0.2, (teraz - _czas) / 1000.0);
            if (s.Odebrane > p.Odebrane) OstatniOdbior = teraz;
            if (s.Wyslane > p.Wyslane) OstatnieWyslanie = teraz;
            Teraz = ((s.Odebrane - p.Odebrane) / t, (s.Wyslane - p.Wyslane) / t);
            Wstaw(Teraz);
        }
        else
        {
            if (s.Odebrane > 0) OstatniOdbior = teraz;
            if (s.Wyslane > 0) OstatnieWyslanie = teraz;
        }
        (_ostatni, _czas) = (s, teraz);
    }

    private void Wstaw((double, double)? p)
    {
        _probki.Enqueue(p);
        while (_probki.Count > Ile) _probki.Dequeue();
    }
}

/// <summary>To, co widzi uzytkownik. NieOdpowiada dotyczy serwera, Zawieszony naszego procesu tunelu.</summary>
public enum Widok { Rozlaczony, Laczy, Polaczony, Bezczynny, NieOdpowiada, Zawieszony, Rozlacza, Blad, SamVxlan }

public static class Ocena
{
    /// <summary>WireGuard uzgadnia klucze co 2 minuty, dopoki cos plynie. Po 3 minutach uzgodnienie juz niczego nie potwierdza.</summary>
    public const int WazneUzgodnienie = 180;

    /// <summary>Tyle czekamy na pierwsza odpowiedz, zanim powiemy, ze jej nie ma.</summary>
    private const int CzasNaOdpowiedz = 15;

    /// <param name="ponownie">Proces tunelu padl i jest uruchamiany od nowa.</param>
    /// <param name="uzgodnienie">Sekundy od ostatniego uzgodnienia, null = jeszcze nie bylo.</param>
    /// <param name="odWyslania">Sekundy, odkad ostatnio cos wyslano, null = nic.</param>
    /// <param name="milczy">Ktorys serwer nie odpowiada na to, co wysylamy (Czujnosc).</param>
    public static Widok Stan(Faza f, bool ponownie, bool maWireGuard, long? uzgodnienie, long sekundyOdStartu, long? odWyslania, bool milczy) => f switch
    {
        Faza.Laczenie => ponownie ? Widok.Zawieszony : Widok.Laczy,
        Faza.NieOdpowiada => Widok.Zawieszony,
        Faza.Rozlaczanie => Widok.Rozlacza,
        Faza.Blad => Widok.Blad,
        Faza.Polaczony when !maWireGuard => Widok.SamVxlan,
        Faza.Polaczony when milczy => Widok.NieOdpowiada,
        Faza.Polaczony when uzgodnienie < WazneUzgodnienie => Widok.Polaczony,
        Faza.Polaczony when uzgodnienie == null && sekundyOdStartu < CzasNaOdpowiedz => Widok.Laczy,
        Faza.Polaczony when uzgodnienie == null => odWyslania == null ? Widok.Bezczynny : Widok.NieOdpowiada,
        Faza.Polaczony => Widok.Bezczynny,   // nic nie wysylamy, wiec nie wiadomo, czy serwer odpowiada
        _ => Widok.Rozlaczony,
    };
}
