// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Kontrolki;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Krotkie pytanie albo komunikat w wygladzie programu (systemowy MessageBox nie ma ciemnego motywu).</summary>
internal sealed class Pytanie : Form
{
    private static Pytanie? _otwarte;
    private int _wybor = -1;

    private Pytanie(string tekst, string[] przyciski, bool uwaga)
    {
        Text = "WG-Frog";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowIcon = ShowInTaskbar = false;
        BackColor = Tafla;
        KeyPreview = true;
        var rzad = new Rzad([new Rozpychacz(), .. przyciski.Select((p, i) => new Przycisk(p, () => { _wybor = i; Close(); }, i == przyciski.Length - 1 ? Rodzaj.Glowny : Rodzaj.Zwykly))]);
        var tresc = new Stos(new Napis(tekst, 14), rzad) { Odstep = 20, Padding = new Padding(S(uwaga ? 64 : 20), S(20), S(20), S(16)), Dock = DockStyle.Fill };
        if (uwaga) tresc.Paint += (_, e) => Rysuj(e.Graphics, Ikona.Ostrzezenie, new RectangleF(S(20), S(20), S(28), S(28)), Uwaga);
        Controls.Add(tresc);
        int w = S(470);
        ClientSize = new Size(w, tresc.GetPreferredSize(new Size(w, 0)).Height);
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Load += (_, _) => PasekTytulu(this);
        // Enter wybiera to, co nic nie psuje: pierwszy przycisk, gdy sa dwa.
        Shown += (_, _) => rzad.Controls[1].Focus();
    }

    /// <summary>Blokada: pytanie zadane przed nia przestaje obowiazywac.</summary>
    public static void Zamknij() => _otwarte?.Close();

    /// <summary>Numer przycisku albo -1 po zamknieciu. Ostatni przycisk to ten, ktory cos robi, wiec fokus ma pierwszy.</summary>
    public static int Zadaj(Control? nad, string tekst, bool uwaga, params string[] przyciski)
    {
        if (_otwarte != null)
        {
            _otwarte.Activate();   // najpierw odpowiedz na to, co juz jest na ekranie (np. "Zakoncz" klikniete z ikony przy zegarze)
            return -1;
        }
        using var p = new Pytanie(tekst, przyciski, uwaga);
        _otwarte = p;
        try { return p.Pokaz(nad); }
        finally { _otwarte = null; }
    }

    private int Pokaz(Control? nad)
    {
        Form? f = nad?.FindForm();
        if (f is { Visible: true })
        {
            StartPosition = FormStartPosition.CenterParent;
            ShowDialog(f);
        }
        else
        {
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = TopMost = true;
            ShowDialog();
        }
        return _wybor;
    }

    public static bool Potwierdz(Control? nad, string tekst, string tak, bool uwaga = false) => Zadaj(nad, tekst, uwaga, T("Anuluj", "Cancel"), tak) == 1;
    public static void Ostrzez(Control? nad, string tekst) => Zadaj(nad, tekst, true, "OK");
}
