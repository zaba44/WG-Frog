// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Kontrolki;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Zapis wybranych tuneli: kopia WG-Frog pod haslem albo zwykle .conf dla innych programow.</summary>
internal sealed class StronaEksportu : Strona
{
    private readonly (IReadOnlyList<Profil> Tunele, Action<List<Profil>, bool> Zapisz, Action Wroc) _d;
    private readonly List<(Profil Profil, PoleWyboru Pole)> _pola = [];
    private readonly Opcja _kopia, _conf;
    private readonly Napis _uwaga = new("", 13, 0, Opis);
    private readonly Przycisk _zapisz, _wszystkie;

    /// <param name="zapisz">Drugi argument: true = kopia z haslem, false = .zip z plikami .conf.</param>
    public StronaEksportu(IReadOnlyList<Profil> tunele, Action<List<Profil>, bool> zapisz, Action wroc)
    {
        _d = (tunele, zapisz, wroc);
        _kopia = new Opcja(T("Kopia WG-Frog zabezpieczona hasłem, ze wszystkimi ustawieniami i VXLAN-em", "Password-protected WG-Frog backup with all settings and VXLAN"), true);
        _conf = new Opcja(T("Archiwum .zip z plikami .conf dla WireGuarda i innych programów", "A .zip archive with .conf files for WireGuard and other programs"));
        _zapisz = new Przycisk(T("Zapisz…", "Save…"), () => _d.Zapisz(Wybrane, _kopia.Checked), Rodzaj.Glowny);
        _wszystkie = new Przycisk("", () =>
        {
            bool zaznacz = _pola.Any(p => !p.Pole.Checked);
            foreach (var (_, p) in _pola) p.Checked = zaznacz;
        });
        foreach (Profil t in tunele.OrderBy(t => t.Nazwa, StringComparer.CurrentCultureIgnoreCase))
        {
            var p = new PoleWyboru(t.Nazwa, true);
            p.CheckedChanged += (_, _) => Policz();
            _pola.Add((t, p));
        }
        _kopia.CheckedChanged += (_, _) => Policz();
        Arkusz(T("Eksport tuneli", "Export tunnels"), wroc, new Stos(_kopia, _conf) { Odstep = 8 }, _uwaga,
            new Rzad(new Napis(T("Tunele", "Tunnels"), 15, 2), new Rozpychacz(), _wszystkie, _zapisz), new Kolumny([.. _pola.Select(p => p.Pole)]) { Odstep = 8 });
        Policz();
    }

    private List<Profil> Wybrane => [.. _pola.Where(p => p.Pole.Checked && (_kopia.Checked || p.Profil.MaWireGuard)).Select(p => p.Profil)];

    private void Policz()
    {
        int n = Wybrane.Count, bez = _pola.Count(p => p.Pole.Checked) - n;
        _zapisz.Enabled = n > 0;
        _zapisz.Ustaw(T($"Zapisz ({n})…", $"Save ({n})…"));
        _wszystkie.Ustaw(_pola.All(p => p.Pole.Checked) ? T("Odznacz wszystkie", "Clear all") : T("Zaznacz wszystkie", "Select all"));
        _uwaga.Ustaw(_kopia.Checked ? T("Otworzy ją WG-Frog na dowolnym komputerze, po podaniu hasła.", "WG-Frog opens it on any computer after you enter the password.")
            : T("Klucze będą w pliku otwartym tekstem. VXLAN i pozostałe ustawienia WG-Frog się nie zapiszą. Spacje i polskie litery w nazwach zostaną zamienione, bo WireGuard ich nie przyjmuje.", "The keys in the file will be plain text. VXLAN and other WG-Frog settings are not saved. Spaces and accented letters in names will be replaced, because WireGuard does not accept them.") +
              (bez > 0 ? T($" Pominięte tunele z samym VXLAN-em: {bez}.", $" Skipped VXLAN-only tunnels: {bez}.") : ""));
    }

    public override Strona Odtworz()
    {
        var s = new StronaEksportu(_d.Tunele, _d.Zapisz, _d.Wroc);
        for (int i = 0; i < _pola.Count; i++) s._pola[i].Pole.Checked = _pola[i].Pole.Checked;
        s._conf.Checked = _conf.Checked;
        return s;
    }
}
