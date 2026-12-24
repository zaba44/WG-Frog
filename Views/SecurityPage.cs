// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Ui;
using FrogVXLAN.Security;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>The second settings tab. Nothing is on by default, and the program imposes nothing.</summary>
internal sealed class SecurityPage : Page
{
    internal interface ISecurityHost
    {
        Vault? Vault { get; }
        void ShowGeneral();
        void ShowNetworks();
        void GoBack();
        void SetPassword();
        void SetPin();
        void RemovePin();
        void TurnOffSecurity();
        void RulesChanged();
        void RequirePasswordAtStart(bool yes);
        void Export();
    }

    private readonly ISecurityHost _window;

    public SecurityPage(ISecurityHost window)
    {
        _window = window;
        Control tabs = SettingsPage.Tabs(2, window.ShowGeneral, window.ShowNetworks, () => { });
        static TextLabel O(string t) => new(t, 13, 0, Muted);
        if (window.Vault is not { } s)
        {
            BuildSheet(T("Ustawienia", "Settings"), window.GoBack, tabs,
                new TextLabel(T("Jak jest teraz", "How it works now"), 15, 2),
                O(T("Klucze tuneli są zaszyfrowane dla Twojego konta Windows. Program o nic nie pyta, a sam skopiowany plik nikomu ich nie odsłoni. ", "Tunnel keys are encrypted for your Windows account. The program does not ask for anything, and a copied file alone does not reveal them. ") +
                  T("Ty też ich jednak nie odczytasz na innym komputerze ani po ponownej instalacji Windows.", "But you cannot read them on another computer or after reinstalling Windows either.")),
                new TextLabel(T("Hasło główne", "Master password"), 15, 2),
                O(T("Dzięki niemu po awarii wystarczy skopiować folder programu na inny komputer i podać hasło. Na tym komputerze nic się nie zmieni, dopóki nie zaznaczysz, co ma być chronione. ", "With it, if the computer fails, just copy the program folder to another one and enter the password. Nothing changes on this computer until you choose what to protect. ") +
                  T("Hasła nie da się odzyskać.", "The password cannot be recovered.")),
                new RowLayout(new ActionButton(T("Ustaw hasło główne…", "Set master password…"), window.SetPassword, ButtonKind.Primary)),
                new TextLabel(T("Kopia bez hasła głównego", "Backup without a master password"), 15, 2), O(T("Na wypadek awarii możesz też zapisać tunele do pliku.", "You can also save the tunnels to a file in case something fails.")),
                new RowLayout(new ActionButton(T("Eksport…", "Export…"), window.Export)));
            return;
        }

        SecurityRules z = s.Rules;
        CheckOption P(string t, bool exists, Action<bool> apply)
        {
            var p = new CheckOption(t, exists);
            p.CheckedChanged += (_, _) => { apply(p.Checked); window.RulesChanged(); };
            return p;
        }
        CheckOption C(string t, ProtectedAction c) => P(t, z.Protects(c), x => z.Protected[(int)c] = x);
        OptionButton M(string t, int minutes)
        {
            var o = new OptionButton(t, z.LockAfterMinutes == minutes);
            o.CheckedChanged += (_, _) => { if (!o.Checked) return; z.LockAfterMinutes = minutes; window.RulesChanged(); };
            return o;
        }
        var atStart = new CheckOption(T("Pytaj o hasło główne po każdym uruchomieniu programu", "Ask for the master password every time the program starts"), s.AsksPasswordAtStart);
        atStart.CheckedChanged += (_, _) => window.RequirePasswordAtStart(atStart.Checked);

        var pin = new ActionButton(z.HasPin ? T("Zmień PIN…", "Change PIN…") : T("Ustaw PIN…", "Set PIN…"), window.SetPin, z.HasPin ? ButtonKind.Normal : ButtonKind.Primary);
        var turnOff = new ActionButton(T("Wyłącz zabezpieczenia…", "Turn off security…"), window.TurnOffSecurity);
        var password = new ActionButton(T("Zmień hasło…", "Change password…"), window.SetPassword);
        BuildSheet(T("Ustawienia", "Settings"), window.GoBack, tabs,
            new TextLabel(T("Hasło główne i PIN", "Master password and PIN"), 15, 2),
            O(T("Hasło główne otwiera tunele na innym komputerze i pozwala zmieniać te ustawienia. PIN to skrót na co dzień. Po 5 błędnych próbach działa już tylko hasło.", "The master password opens the tunnels on another computer and lets you change these settings. The PIN is a shortcut for everyday use. After 5 wrong attempts only the password works.")),
            z.HasPin ? new RowLayout(password, pin, new ActionButton(T("Usuń PIN", "Remove PIN"), window.RemovePin), new Spacer(), turnOff) : new RowLayout(password, pin, new Spacer(), turnOff),
            new TextLabel(z.HasPin ? T("Pytaj o PIN przed", "Ask for the PIN before") : T("Pytaj o hasło główne przed", "Ask for the master password before"), 15, 2),
            new StackLayout(C(T("otwarciem okna i listy przy zegarze", "opening the window and the tray list"), ProtectedAction.Window), C(T("pokazaniem, kopiowaniem i eksportem kluczy", "showing, copying and exporting keys"), ProtectedAction.Keys), C(T("dodaniem, zmianą i usunięciem tunelu", "adding, editing and deleting a tunnel"), ProtectedAction.Changes),
                C(T("połączeniem tunelu", "connecting a tunnel"), ProtectedAction.Connecting), C(T("rozłączeniem tunelu i zamknięciem programu", "disconnecting a tunnel and quitting the program"), ProtectedAction.Disconnecting)) { Gap = 8 },
            O(T("Po odblokowaniu program nie pyta ponownie aż do następnej blokady. Inną zasadę dla pojedynczego tunelu ustawisz w „Zmień”. Tunele z „Łącz przy starcie” łączą się po starcie bez pytania.", "Once unlocked, the program does not ask again until the next lock. You can set a different rule for a single tunnel under “Edit”. Tunnels with “Connect at startup” connect at startup without asking.")),
            new TextLabel(T("Blokuj ponownie po", "Lock again after"), 15, 2),
            new RowLayout(M("1 min", 1), M("5 min", 5), M("15 min", 15), M("60 min", 60), M(T("nigdy", "never"), 0)) { Gap = 18 },
            O(T("Liczy się czas bez klawiatury i myszy w oknie WG-Frog. Połączone tunele działają dalej.", "This counts time without keyboard or mouse in the WG-Frog window. Connected tunnels keep working.")),
            new StackLayout(P(T("schowaniu okna do ikony przy zegarze", "hiding the window to the tray"), z.LockWhenHidden, x => z.LockWhenHidden = x), P(T("zablokowaniu albo uśpieniu Windows", "locking Windows or going to sleep"), z.LockOnSessionLock, x => z.LockOnSessionLock = x)) { Gap = 8 },
            new TextLabel(T("Szyfrowanie samym hasłem", "Encryption with the password only"), 15, 2), atStart,
            O(T("Samo konto Windows nie wystarczy wtedy do odczytania kluczy. Tunele z „Łącz przy starcie” zaczekają, aż podasz hasło. Przy BitLockerze i dobrym haśle do Windows zwykle nie jest to potrzebne.", "Your Windows account alone will then not be enough to read the keys. Tunnels with “Connect at startup” wait until you enter the password. With BitLocker and a good Windows password this is usually not needed.")));
    }

    public override Page Recreate() => new SecurityPage(_window);
}
