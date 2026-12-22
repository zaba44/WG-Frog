// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Zabezpieczenia;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Druga zakladka ustawien. Domyslnie nic nie jest wlaczone i program niczego nie narzuca.</summary>
internal sealed class StronaZabezpieczen : Strona
{
    internal interface IZabezpieczenia
    {
        Sejf? Sejf { get; }
        void PokazOgolne();
        void PokazSieci();
        void Wroc();
        void UstawHaslo();
        void UstawPin();
        void UsunPin();
        void WylaczZabezpieczenia();
        void ZmienionoZasady();
        void WymagajHaslaPoStarcie(bool tak);
        void Eksportuj();
    }

    private readonly IZabezpieczenia _okno;

    public StronaZabezpieczen(IZabezpieczenia okno)
    {
        _okno = okno;
        Control zakladki = StronaUstawien.Zakladki(2, okno.PokazOgolne, okno.PokazSieci, () => { });
        static Napis O(string t) => new(t, 13, 0, Opis);
        if (okno.Sejf is not { } s)
        {
            Arkusz(T("Ustawienia", "Settings"), okno.Wroc, zakladki,
                new Napis(T("Jak jest teraz", "How it works now"), 15, 2),
                O(T("Klucze tuneli są zaszyfrowane dla Twojego konta Windows. Program o nic nie pyta, a sam skopiowany plik nikomu ich nie odsłoni. ", "Tunnel keys are encrypted for your Windows account. The program does not ask for anything, and a copied file alone does not reveal them. ") +
                  T("Ty też ich jednak nie odczytasz na innym komputerze ani po ponownej instalacji Windows.", "But you cannot read them on another computer or after reinstalling Windows either.")),
                new Napis(T("Hasło główne", "Master password"), 15, 2),
                O(T("Dzięki niemu po awarii wystarczy skopiować folder programu na inny komputer i podać hasło. Na tym komputerze nic się nie zmieni, dopóki nie zaznaczysz, co ma być chronione. ", "With it, if the computer fails, just copy the program folder to another one and enter the password. Nothing changes on this computer until you choose what to protect. ") +
                  T("Hasła nie da się odzyskać.", "The password cannot be recovered.")),
                new Rzad(new Przycisk(T("Ustaw hasło główne…", "Set master password…"), okno.UstawHaslo, Rodzaj.Glowny)),
                new Napis(T("Kopia bez hasła głównego", "Backup without a master password"), 15, 2), O(T("Na wypadek awarii możesz też zapisać tunele do pliku.", "You can also save the tunnels to a file in case something fails.")),
                new Rzad(new Przycisk(T("Eksport…", "Export…"), okno.Eksportuj)));
            return;
        }

        Zasady z = s.Zasady;
        PoleWyboru P(string t, bool jest, Action<bool> ustaw)
        {
            var p = new PoleWyboru(t, jest);
            p.CheckedChanged += (_, _) => { ustaw(p.Checked); okno.ZmienionoZasady(); };
            return p;
        }
        PoleWyboru C(string t, Czynnosc c) => P(t, z.Chroni(c), x => z.Chronione[(int)c] = x);
        Opcja M(string t, int minuty)
        {
            var o = new Opcja(t, z.BlokujPoMinutach == minuty);
            o.CheckedChanged += (_, _) => { if (!o.Checked) return; z.BlokujPoMinutach = minuty; okno.ZmienionoZasady(); };
            return o;
        }
        var poStarcie = new PoleWyboru(T("Pytaj o hasło główne po każdym uruchomieniu programu", "Ask for the master password every time the program starts"), s.HasloPoStarcie);
        poStarcie.CheckedChanged += (_, _) => okno.WymagajHaslaPoStarcie(poStarcie.Checked);

        var pin = new Przycisk(z.MaPin ? T("Zmień PIN…", "Change PIN…") : T("Ustaw PIN…", "Set PIN…"), okno.UstawPin, z.MaPin ? Rodzaj.Zwykly : Rodzaj.Glowny);
        var wylacz = new Przycisk(T("Wyłącz zabezpieczenia…", "Turn off security…"), okno.WylaczZabezpieczenia);
        var haslo = new Przycisk(T("Zmień hasło…", "Change password…"), okno.UstawHaslo);
        Arkusz(T("Ustawienia", "Settings"), okno.Wroc, zakladki,
            new Napis(T("Hasło główne i PIN", "Master password and PIN"), 15, 2),
            O(T("Hasło główne otwiera tunele na innym komputerze i pozwala zmieniać te ustawienia. PIN to skrót na co dzień. Po 5 błędnych próbach działa już tylko hasło.", "The master password opens the tunnels on another computer and lets you change these settings. The PIN is a shortcut for everyday use. After 5 wrong attempts only the password works.")),
            z.MaPin ? new Rzad(haslo, pin, new Przycisk(T("Usuń PIN", "Remove PIN"), okno.UsunPin), new Rozpychacz(), wylacz) : new Rzad(haslo, pin, new Rozpychacz(), wylacz),
            new Napis(z.MaPin ? T("Pytaj o PIN przed", "Ask for the PIN before") : T("Pytaj o hasło główne przed", "Ask for the master password before"), 15, 2),
            new Stos(C(T("otwarciem okna i listy przy zegarze", "opening the window and the tray list"), Czynnosc.Okno), C(T("pokazaniem, kopiowaniem i eksportem kluczy", "showing, copying and exporting keys"), Czynnosc.Klucze), C(T("dodaniem, zmianą i usunięciem tunelu", "adding, editing and deleting a tunnel"), Czynnosc.Zmiany),
                C(T("połączeniem tunelu", "connecting a tunnel"), Czynnosc.Laczenie), C(T("rozłączeniem tunelu i zamknięciem programu", "disconnecting a tunnel and quitting the program"), Czynnosc.Rozlaczanie)) { Odstep = 8 },
            O(T("Po odblokowaniu program nie pyta ponownie aż do następnej blokady. Inną zasadę dla pojedynczego tunelu ustawisz w „Zmień”. Tunele z „Łącz przy starcie” łączą się po starcie bez pytania.", "Once unlocked, the program does not ask again until the next lock. You can set a different rule for a single tunnel under “Edit”. Tunnels with “Connect at startup” connect at startup without asking.")),
            new Napis(T("Blokuj ponownie po", "Lock again after"), 15, 2),
            new Rzad(M("1 min", 1), M("5 min", 5), M("15 min", 15), M("60 min", 60), M(T("nigdy", "never"), 0)) { Odstep = 18 },
            O(T("Liczy się czas bez klawiatury i myszy w oknie WG-Frog. Połączone tunele działają dalej.", "This counts time without keyboard or mouse in the WG-Frog window. Connected tunnels keep working.")),
            new Stos(P(T("schowaniu okna do ikony przy zegarze", "hiding the window to the tray"), z.BlokujPoSchowaniu, x => z.BlokujPoSchowaniu = x), P(T("zablokowaniu albo uśpieniu Windows", "locking Windows or going to sleep"), z.BlokujZWindows, x => z.BlokujZWindows = x)) { Odstep = 8 },
            new Napis(T("Szyfrowanie samym hasłem", "Encryption with the password only"), 15, 2), poStarcie,
            O(T("Samo konto Windows nie wystarczy wtedy do odczytania kluczy. Tunele z „Łącz przy starcie” zaczekają, aż podasz hasło. Przy BitLockerze i dobrym haśle do Windows zwykle nie jest to potrzebne.", "Your Windows account alone will then not be enough to read the keys. Tunnels with “Connect at startup” wait until you enter the password. With BitLocker and a good Windows password this is usually not needed.")));
    }

    public override Strona Odtworz() => new StronaZabezpieczen(_okno);
}
