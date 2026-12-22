// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using FrogVXLAN.Siec;
using FrogVXLAN.WireGuard;

namespace FrogVXLAN.Procesy;

/// <summary>Sieci pokrywaja sie z innym polaczeniem, a uzytkownik jeszcze nie wybral, co z tym zrobic.</summary>
public sealed class NierozstrzygnietaKolizja(string opis) : Exception(T("Sieci się pokrywają. ", "Networks overlap. ") + opis + T(" Włącz ten tunel ręcznie i wybierz, co zrobić.", " Turn this tunnel on manually and choose what to do."));

/// <summary>Laczenie bez uzytkownika przed ekranem, w oknie i w usludze: uzywa tylko tego, co juz kiedys wybral.</summary>
public static class Plan
{
    public static Zlecenie Samoczynnie(Profil p, string karta, Action<string> dziennik)
    {
        if (p.Vxlan != null && InstalatorKarty.Znajdz() == null) throw new InvalidOperationException(T("Nie ma karty VXLAN. Załóż ją w ustawieniach.", "There is no VXLAN adapter. Create it in Settings."));
        var z = new Zlecenie { Nazwa = p.Nazwa, Id = p.Id, WireGuard = p.Tekst, Vxlan = p.Vxlan };
        if (!p.MaWireGuard) return z;
        KonfiguracjaWg k = KonfiguracjaWg.Parsuj(z.WireGuard);
        z.Dns = p.Vxlan == null || !p.TylkoVxlan;
        Rozstrzygnij(z, p, p.Trasy(k), [.. k.Adresy.Select(a => a.Siec)], Kolizje.Zajete(karta), Kolizje.Nietykalne(), Kolizje.Bramy(), dziennik);
        return z;
    }

    internal static void Rozstrzygnij(Zlecenie z, Profil p, List<IPNetwork> trasy, IPNetwork[] adresy, List<SiecZajeta> zajete, HashSet<IPAddress> nietykalne, HashSet<IPAddress> bramy, Action<string> dziennik)
    {
        var (kolizje, zgodne) = Kolizje.Podziel(Kolizje.Nowego(trasy, adresy, zajete), p.CalaSiec, bramy);
        foreach (Kolizja k in zgodne) dziennik(T($"{k.Informacja} Tak wybrano poprzednio.", $"{k.Informacja} This is what you chose before."));
        if (kolizje.Count > 0)
        {
            IPNetwork[] zle = [.. kolizje.Select(x => x.Nowa).Distinct()];
            List<IPAddress> wybrane = Kolizje.WybranePoprzednio(p, zle, nietykalne);
            if (wybrane.Count == 0 || Kolizje.SprawdzAdresy(wybrane, trasy, nietykalne, zajete) != null) throw new NierozstrzygnietaKolizja(string.Join(" ", kolizje.Select(k => k.Opis)));
            dziennik(T($"Używam adresów wybranych poprzednio: {string.Join(", ", wybrane)}.", $"Using the addresses chosen before: {string.Join(", ", wybrane)}."));
            trasy = Kolizje.Zawez(trasy, zle, wybrane);
            z.AdresyJakoHost = adresy.Any(a => zle.Any(s => s.Zawiera(a)));
        }
        z.Trasy = [.. trasy.Select(s => s.ToString())];
    }
}
