// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Ui;
using FrogVXLAN.WireGuard;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>Moving tunnels from the WireGuard app: first shows what is in the files, and only then adds the selected ones.</summary>
internal sealed class ImportPage : Page
{
    private readonly (Func<string[]> Pick, Func<string[], List<ImportedTunnel>> Read, Action<List<ImportedTunnel>> Add, Action GoBack) _d;
    private readonly List<(ImportedTunnel Tunnel, CheckOption Field)> _options = [];
    private readonly StackLayout _list = new() { Gap = 8 };
    private readonly TextLabel _header = new("", 15, 2);
    private readonly ActionButton _importButton;
    private List<ImportedTunnel> _tunnels = [];
    private HashSet<string> _unchecked = [];

    /// <param name="pick">The file dialog; an empty array = canceled.</param>
    public ImportPage(Func<string[]> pick, Func<string[], List<ImportedTunnel>> read, Action<List<ImportedTunnel>> add, Action goBack)
    {
        _d = (pick, read, add, goBack);
        _importButton = new ActionButton(T("Importuj", "Import"), () => _d.Add([.. _options.Where(p => p.Field.Checked).Select(p => p.Tunnel)]), ButtonKind.Primary);
        BuildSheet(T("Import tuneli", "Import tunnels"), goBack,
            new TextLabel(T("W aplikacji WireGuard kliknij strzałkę obok „Dodaj tunel”, wybierz eksport wszystkich tuneli do pliku .zip i wskaż ten plik tutaj. Możesz też wybrać pojedyncze pliki .conf (kilka naraz) albo kopię WG-Frog (.wgfrog).", "In the WireGuard app click the arrow next to “Add Tunnel”, export all tunnels to a .zip file and choose that file here. You can also choose individual .conf files (several at once) or a WG-Frog backup (.wgfrog)."), 14, 0, Muted),
            new RowLayout(new ActionButton(T("Wybierz plik…", "Choose file…"), PickFiles)), _header, _list,
            new RowLayout(new Spacer(), new ActionButton(T("Anuluj", "Cancel"), goBack), _importButton));
        ShowTunnels();
    }

    public override Page Recreate()
    {
        var s = new ImportPage(_d.Pick, _d.Read, _d.Add, _d.GoBack) { _tunnels = _tunnels, _unchecked = [.. _options.Where(p => !p.Field.Checked).Select(p => p.Tunnel.Name)] };
        s.ShowTunnels();
        return s;
    }

    private void PickFiles()
    {
        string[] files = _d.Pick();
        if (files.Length > 0) LoadFiles(files);
    }

    public void LoadFiles(string[] files)
    {
        _tunnels = _d.Read(files);
        _unchecked.Clear();
        ShowTunnels();
    }

    private void ShowTunnels()
    {
        foreach (Control c in _list.Controls.Cast<Control>().ToArray()) c.Dispose();
        _options.Clear();
        foreach (ImportedTunnel t in _tunnels.OrderBy(t => !t.CanAdd))
        {
            if (t.CanAdd)
            {
                var p = new CheckOption(t.Name, !_unchecked.Contains(t.Name));
                p.CheckedChanged += (_, _) => UpdateCount();
                _options.Add((t, p));
                _list.Controls.Add(p);
            }
            else _list.Controls.Add(new TextLabel(t.Name, 14, 0, Muted));
            if (t.Note.Length > 0) _list.Controls.Add(new IndentedLayout(new TextLabel(t.Note, 12, 0, t.State == ImportState.Error ? Warn : Muted)));
        }
        int newCount = _options.Count, rest = _tunnels.Count - newCount;
        _header.SetText(_tunnels.Count == 0 ? "" : T($"Do dodania: {newCount}", $"To add: {newCount}") + (rest > 0 ? T($", pominięte: {rest}", $", skipped: {rest}") : ""));
        _header.Skipped = _tunnels.Count == 0;
        UpdateCount();
        LayoutPanel.Relayout(_list);
    }

    private void UpdateCount()
    {
        int n = _options.Count(p => p.Field.Checked);
        _importButton.Enabled = n > 0;
        _importButton.SetText(n > 0 ? T($"Importuj ({n})", $"Import ({n})") : T("Importuj", "Import"));
    }

    private sealed class IndentedLayout : StackLayout
    {
        public IndentedLayout(Control c) : base(c) => Padding = new Padding(S(25), 0, 0, 0);
    }
}
