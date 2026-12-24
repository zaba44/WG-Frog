// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Ui;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>Saving selected tunnels: a password-protected WG-Frog backup or plain .conf files for other programs.</summary>
internal sealed class ExportPage : Page
{
    private readonly (IReadOnlyList<TunnelProfile> Tunnels, Action<List<TunnelProfile>, bool> Save, Action GoBack) _d;
    private readonly List<(TunnelProfile Profile, CheckOption Field)> _options = [];
    private readonly OptionButton _backup, _conf;
    private readonly TextLabel _note = new("", 13, 0, Muted);
    private readonly ActionButton _saveButton, _allButton;

    /// <param name="save">Second argument: true = a backup with a password, false = a .zip with .conf files.</param>
    public ExportPage(IReadOnlyList<TunnelProfile> tunnels, Action<List<TunnelProfile>, bool> save, Action goBack)
    {
        _d = (tunnels, save, goBack);
        _backup = new OptionButton(T("Kopia WG-Frog zabezpieczona hasłem, ze wszystkimi ustawieniami i VXLAN-em", "Password-protected WG-Frog backup with all settings and VXLAN"), true);
        _conf = new OptionButton(T("Archiwum .zip z plikami .conf dla WireGuarda i innych programów", "A .zip archive with .conf files for WireGuard and other programs"));
        _saveButton = new ActionButton(T("Zapisz…", "Save…"), () => _d.Save(SelectedProfiles, _backup.Checked), ButtonKind.Primary);
        _allButton = new ActionButton("", () =>
        {
            bool check = _options.Any(p => !p.Field.Checked);
            foreach (var (_, p) in _options) p.Checked = check;
        });
        foreach (TunnelProfile t in tunnels.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var p = new CheckOption(t.Name, true);
            p.CheckedChanged += (_, _) => UpdateCount();
            _options.Add((t, p));
        }
        _backup.CheckedChanged += (_, _) => UpdateCount();
        BuildSheet(T("Eksport tuneli", "Export tunnels"), goBack, new StackLayout(_backup, _conf) { Gap = 8 }, _note,
            new RowLayout(new TextLabel(T("Tunele", "Tunnels"), 15, 2), new Spacer(), _allButton, _saveButton), new ColumnLayout([.. _options.Select(p => p.Field)]) { Gap = 8 });
        UpdateCount();
    }

    private List<TunnelProfile> SelectedProfiles => [.. _options.Where(p => p.Field.Checked && (_backup.Checked || p.Profile.HasWireGuard)).Select(p => p.Profile)];

    private void UpdateCount()
    {
        int n = SelectedProfiles.Count, without = _options.Count(p => p.Field.Checked) - n;
        _saveButton.Enabled = n > 0;
        _saveButton.SetText(T($"Zapisz ({n})…", $"Save ({n})…"));
        _allButton.SetText(_options.All(p => p.Field.Checked) ? T("Odznacz wszystkie", "Clear all") : T("Zaznacz wszystkie", "Select all"));
        _note.SetText(_backup.Checked ? T("Otworzy ją WG-Frog na dowolnym komputerze, po podaniu hasła.", "WG-Frog opens it on any computer after you enter the password.")
            : T("Klucze będą w pliku otwartym tekstem. VXLAN i pozostałe ustawienia WG-Frog się nie zapiszą. Spacje i polskie litery w nazwach zostaną zamienione, bo WireGuard ich nie przyjmuje.", "The keys in the file will be plain text. VXLAN and other WG-Frog settings are not saved. Spaces and accented letters in names will be replaced, because WireGuard does not accept them.") +
              (without > 0 ? T($" Pominięte tunele z samym VXLAN-em: {without}.", $" Skipped VXLAN-only tunnels: {without}.") : ""));
    }

    public override Page Recreate()
    {
        var s = new ExportPage(_d.Tunnels, _d.Save, _d.GoBack);
        for (int i = 0; i < _options.Count; i++) s._options[i].Field.Checked = _options[i].Field.Checked;
        s._conf.Checked = _conf.Checked;
        return s;
    }
}
