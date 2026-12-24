// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Ui;
using FrogVXLAN.Processes;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>The menu under the right mouse button (or the menu key) on a tunnel in the list.</summary>
internal sealed class TunnelMenu : ContextMenuStrip
{
    private sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Surface;
        public override Color ImageMarginGradientBegin => Surface;
        public override Color ImageMarginGradientMiddle => Surface;
        public override Color ImageMarginGradientEnd => Surface;
        public override Color MenuBorder => Outline;
        public override Color MenuItemBorder => Highlight;
        public override Color MenuItemSelected => Highlight;
        public override Color SeparatorDark => Outline;
        public override Color SeparatorLight => Surface;
    }

    private sealed class MenuRenderer() : ToolStripProfessionalRenderer(new MenuColors())
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Ink : Muted;
            base.OnRenderItemText(e);
        }
    }

    private readonly IMainWindow _window;

    public TunnelMenu(IMainWindow window)
    {
        _window = window;
        Renderer = new MenuRenderer();
        ShowImageMargin = false;
        Font = F(14);
        BackColor = Surface;
        Opening += (_, e) => e.Cancel = SourceControl is not TunnelRow { Tunnel: var t } || !FillFor(t);   // Windows Forms cancels an empty menu before we fill it
    }

    internal bool FillFor(TunnelProcess t)
    {
        while (Items.Count > 0) Items[0].Dispose();
        _window.SelectedTunnel = t;
        bool free = !_window.IsBusy;
        Add(t.IsActive ? T("Rozłącz", "Disconnect") : T("Połącz", "Connect"), _window.Toggle, t.IsActive ? t.Phase != TunnelPhase.Disconnecting : free);
        Add(t.IsActive ? T("Podgląd konfiguracji", "View configuration") : T("Zmień…", "Edit…"), _window.Edit, t.IsActive ? t.Profile.HasWireGuard : free);
        Add(t.Profile.IsFavorite ? T("Usuń z ulubionych", "Remove from favourites") : T("Dodaj do ulubionych", "Add to favourites"), x => _window.SetFavorite(x, !x.Profile.IsFavorite), true);
        Items.Add(new ToolStripSeparator());
        Add(T("Zapisz .conf…", "Save .conf…"), _window.SaveConf, t.Profile.HasWireGuard);
        Add(T("Kopiuj konfigurację z kluczami", "Copy configuration with keys"), _window.CopyConfig, t.Profile.HasWireGuard);
        Items.Add(new ToolStripSeparator());
        Add(T("Usuń…", "Delete…"), _window.Remove, !t.IsActive && free);
        return true;

        void Add(string text, Action<TunnelProcess> what, bool allowed)
        {
            var p = new ToolStripMenuItem(text) { Enabled = allowed, Padding = new Padding(S(4), S(3), S(4), S(3)) };
            p.Click += (_, _) => BeginInvoke(() => what(t));   // let the menu disappear first: the action may open a dialog or rebuild the list
            Items.Add(p);
        }
    }
}
