// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Procesy;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Menu pod prawym przyciskiem (albo klawiszem menu) na tunelu z listy.</summary>
internal sealed class MenuTunelu : ContextMenuStrip
{
    private sealed class Barwy : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Tafla;
        public override Color ImageMarginGradientBegin => Tafla;
        public override Color ImageMarginGradientMiddle => Tafla;
        public override Color ImageMarginGradientEnd => Tafla;
        public override Color MenuBorder => Obrys;
        public override Color MenuItemBorder => Wybor;
        public override Color MenuItemSelected => Wybor;
        public override Color SeparatorDark => Obrys;
        public override Color SeparatorLight => Tafla;
    }

    private sealed class Malarz() : ToolStripProfessionalRenderer(new Barwy())
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Tekst : Opis;
            base.OnRenderItemText(e);
        }
    }

    private readonly IOkno _okno;

    public MenuTunelu(IOkno okno)
    {
        _okno = okno;
        Renderer = new Malarz();
        ShowImageMargin = false;
        Font = F(14);
        BackColor = Tafla;
        Opening += (_, e) => e.Cancel = SourceControl is not WierszTunelu { Tunel: var t } || !Wypelnij(t);   // puste menu Windows Forms anuluje, zanim je wypelnimy
    }

    internal bool Wypelnij(TunelProces t)
    {
        while (Items.Count > 0) Items[0].Dispose();
        _okno.Zaznaczony = t;
        bool wolne = !_okno.Zajety;
        Dodaj(t.Aktywny ? T("Rozłącz", "Disconnect") : T("Połącz", "Connect"), _okno.Przelacz, t.Aktywny ? t.Faza != Faza.Rozlaczanie : wolne);
        Dodaj(t.Aktywny ? T("Podgląd konfiguracji", "View configuration") : T("Zmień…", "Edit…"), _okno.Edytuj, t.Aktywny ? t.Profil.MaWireGuard : wolne);
        Dodaj(t.Profil.Ulubiony ? T("Usuń z ulubionych", "Remove from favourites") : T("Dodaj do ulubionych", "Add to favourites"), x => _okno.ZmienUlubiony(x, !x.Profil.Ulubiony), true);
        Items.Add(new ToolStripSeparator());
        Dodaj(T("Zapisz .conf…", "Save .conf…"), _okno.ZapiszConf, t.Profil.MaWireGuard);
        Dodaj(T("Kopiuj konfigurację z kluczami", "Copy configuration with keys"), _okno.KopiujKonfiguracje, t.Profil.MaWireGuard);
        Items.Add(new ToolStripSeparator());
        Dodaj(T("Usuń…", "Delete…"), _okno.Usun, !t.Aktywny && wolne);
        return true;

        void Dodaj(string tekst, Action<TunelProces> co, bool wolno)
        {
            var p = new ToolStripMenuItem(tekst) { Enabled = wolno, Padding = new Padding(S(4), S(3), S(4), S(3)) };
            p.Click += (_, _) => BeginInvoke(() => co(t));   // najpierw menu niech zniknie: czynnosc moze otworzyc okno albo przebudowac liste
            Items.Add(p);
        }
    }
}
