// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Ui;
using FrogVXLAN.Security;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>The PIN or master password field. The same content on the lock page and in the small dialog over the program.</summary>
internal sealed class UnlockPanel : StackLayout
{
    private readonly Vault _vault;
    private readonly Func<bool> _save;
    private readonly Action _onSuccess;
    private readonly TextLabel _description = new("", 14, 0, Muted), _error = new("", 13, 0, Warn);
    private readonly TextField _field = new("");
    private readonly ActionButton _switchButton;
    private readonly RowLayout _switchRow;
    private bool _passwordMode;

    /// <param name="save">Saves the file: the attempt counter must survive killing the program.</param>
    /// <param name="passwordOnly">Changing security settings needs the password; the PIN is not enough.</param>
    public UnlockPanel(Vault vault, Func<bool> save, Action onSuccess, bool passwordOnly = false, ActionButton? cancel = null)
    {
        (_vault, _save, _onSuccess) = (vault, save, onSuccess);
        Gap = 12;
        _field.Inner.UseSystemPasswordChar = true;
        _field.Inner.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = e.Handled = true;
            Submit();
        };
        _switchButton = new ActionButton("", () => SetMode(!_passwordMode), ButtonKind.Flat);
        _switchRow = new RowLayout(_switchButton);
        _switchRow.Skip(passwordOnly || !vault.PinWorks);
        Control[] buttons = cancel == null ? [new ActionButton(T("Odblokuj", "Unlock"), Submit, ButtonKind.Primary)] : [cancel, new ActionButton(T("Odblokuj", "Unlock"), Submit, ButtonKind.Primary)];
        Controls.AddRange([_description, _field, _error, new RowLayout([_switchRow, new Spacer(), .. buttons])]);
        SetMode(passwordOnly || !vault.PinWorks);
    }

    private void SetMode(bool password)
    {
        _passwordMode = password;
        _description.SetText(!password ? T("Podaj PIN.", "Enter your PIN.")
            : _vault.IsForeign ? T("Te tunele zapisano na innym komputerze albo koncie Windows. Podaj hasło główne, a program przypisze je do tego komputera.", "These tunnels were saved on another computer or Windows account. Enter the master password and the program will assign them to this computer.")
            : !_vault.IsOpen ? T("Podaj hasło główne, żeby odszyfrować tunele.", "Enter the master password to decrypt the tunnels.")
            : _vault.Rules.HasPin && !_vault.PinWorks ? T("PIN został zablokowany po 5 błędnych próbach. Podaj hasło główne.", "The PIN is blocked after 5 wrong attempts. Enter the master password.")
            : T("Podaj hasło główne.", "Enter the master password."));
        _switchButton.SetText(password ? T("Użyj PIN-u", "Use PIN") : T("Użyj hasła głównego", "Use master password"));
        _field.Inner.AccessibleName = password ? T("Hasło główne", "Master password") : T("PIN", "PIN");
        ShowError("");
        _field.Value = "";
        FocusField();
    }

    private void ShowError(string t)
    {
        _error.SetText(t);
        _error.Skipped = t.Length == 0;
        Relayout(_error);
    }

    public void FocusField() => _field.Inner.Focus();

    private void Submit()
    {
        string t = _field.Value;
        if (t.Length == 0) return;
        _field.Value = "";
        if (_passwordMode)
        {
            Cursor = Cursors.WaitCursor;
            bool ok = _vault.OpenWithPassword(t);
            Cursor = Cursors.Default;
            if (!ok) { ShowError(T("Hasło się nie zgadza.", "Wrong password.")); return; }
            _save();   // a new account envelope or a reset counter
            _onSuccess();
            return;
        }
        switch (_vault.CheckPin(t, _save))
        {
            case PinResult.Correct: _onSuccess(); break;
            case PinResult.Wrong: ShowError(T($"Zły PIN. Zostało prób: {_vault.AttemptsLeft}.", $"Wrong PIN. Attempts left: {_vault.AttemptsLeft}.")); break;
            case PinResult.NotSaved:
                _switchRow.Skip(true);
                SetMode(true);
                ShowError(T("Nie udało się zapisać licznika prób, więc PIN teraz nie działa.", "The attempt counter could not be saved, so the PIN does not work right now."));
                break;
            default:
                _switchRow.Skip(true);
                SetMode(true);
                break;
        }
    }
}

/// <summary>Covers the whole program until the PIN or the password is entered.</summary>
internal sealed class LockPage : Page
{
    private readonly (Vault Vault, Func<bool> Save, Action OnSuccess) _d;
    private readonly Card _card;
    private readonly UnlockPanel _field;

    private sealed class FrogHead : Control
    {
        public FrogHead() => SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        public override Size GetPreferredSize(Size m) => new(S(110), S(110));
        protected override void OnPaint(PaintEventArgs e) => DrawPicture(e.Graphics, FrogImage, new Rectangle((Width - Height) / 2, 0, Height, Height));
    }

    public LockPage(Vault vault, Func<bool> save, Action onSuccess)
    {
        _d = (vault, save, onSuccess);
        _field = new UnlockPanel(vault, save, onSuccess);
        _card = new Card(new FrogHead(), new TextLabel(T("WG-Frog jest zablokowany", "WG-Frog is locked"), 22, 2), _field) { Gap = 14, Padding = new Padding(S(24)) };
        Controls.Add(_card);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_card == null) return;
        int w = Math.Min(Width - S(40), S(440)), h = _card.GetPreferredSize(new Size(w, 0)).Height;
        _card.SetBounds((Width - w) / 2, Math.Max(S(10), (Height - h) / 2 - S(20)), w, h);
    }

    public override Page Recreate() => new LockPage(_d.Vault, _d.Save, _d.OnSuccess);
    public void FocusField() => _field.FocusField();
}

/// <summary>A small dialog in the program's style. Only one can be open at a time.</summary>
internal class SmallDialog : Form
{
    private static SmallDialog? _open;
    protected bool OnSuccess;

    /// <summary>The lock cancels the consent on which the dialog was opened, for example to change the password.</summary>
    public static void CloseOpen() => _open?.Close();

    protected SmallDialog()
    {
        Text = "WG-Frog";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowIcon = ShowInTaskbar = false;
        BackColor = Surface;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Load += (_, _) => StyleTitleBar(this);
    }

    protected void SetContent(StackLayout content)
    {
        content.Dock = DockStyle.Fill;
        content.Padding = new Padding(S(20), S(20), S(20), S(16));
        Controls.Add(content);
        int w = S(440);
        int H() => content.GetPreferredSize(new Size(w, 0)).Height;
        ClientSize = new Size(w, H());
        content.Layout += (_, _) => { if (H() is int h && h > ClientSize.Height) ClientSize = new Size(w, h); };   // the error message comes later
    }

    protected bool ShowOver(Control? owner)
    {
        if (_open != null) { _open.Activate(); return false; }
        _open = this;
        try
        {
            if (owner?.FindForm() is { Visible: true } f)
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
            return OnSuccess;
        }
        finally { _open = null; }
    }
}

internal sealed class UnlockDialog : SmallDialog
{
    internal UnlockDialog(Vault vault, Func<bool> save, string purpose, bool passwordOnly)
    {
        var field = new UnlockPanel(vault, save, () => { OnSuccess = true; Close(); }, passwordOnly, new ActionButton(T("Anuluj", "Cancel"), Close));
        SetContent(new StackLayout(new TextLabel(purpose, 18, 2), field) { Gap = 10 });
        Shown += (_, _) => field.FocusField();
    }

    public static bool Prompt(Control? owner, Vault vault, Func<bool> save, string purpose, bool passwordOnly)
    {
        using var o = new UnlockDialog(vault, save, purpose, passwordOnly);
        return o.ShowOver(owner);
    }
}

/// <summary>Entering a new password or PIN (two fields) or a backup password (one).</summary>
internal sealed class SecretDialog : SmallDialog
{
    private readonly TextField _a = new(""), _b = new("");
    private readonly TextLabel _error = new("", 13, 0, Warn) { Skipped = true };
    private readonly bool _twice;
    private readonly Func<string, string?> _validate;
    private string _result = "";

    /// <param name="validate">An error description or null.</param>
    internal SecretDialog(string title, string description, string field, bool twice, string button, Func<string, string?> validate)
    {
        (_twice, _validate) = (twice, validate);
        foreach (TextField p in new[] { _a, _b })
        {
            p.Inner.UseSystemPasswordChar = true;
            p.Inner.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = e.Handled = true;
                if (p == _a && twice) _b.Inner.Focus(); else Submit();
            };
        }
        var show = new CheckOption(T("Pokaż wpisywane znaki", "Show typed characters"), false);
        show.CheckedChanged += (_, _) => _a.Inner.UseSystemPasswordChar = _b.Inner.UseSystemPasswordChar = !show.Checked;
        static StackLayout WithCaption(string n, TextField p)
        {
            p.Inner.AccessibleName = n;
            return new StackLayout(new TextLabel(n), p) { Gap = 5 };
        }
        Control[] fields = twice ? [WithCaption(field, _a), WithCaption(T("Powtórz", "Repeat"), _b)] : [WithCaption(field, _a)];
        SetContent(new StackLayout([new TextLabel(title, 18, 2), new TextLabel(description, 14, 0, Muted), .. fields, show, _error,
            new RowLayout(new Spacer(), new ActionButton(T("Anuluj", "Cancel"), Close), new ActionButton(button, Submit, ButtonKind.Primary))]) { Gap = 12 });
        Shown += (_, _) => _a.Inner.Focus();
    }

    private void Submit()
    {
        Cursor = Cursors.WaitCursor;
        string? b = _validate(_a.Value) ?? (_twice && _a.Value != _b.Value ? T("Oba wpisy muszą być takie same.", "Both entries must match.") : null);
        Cursor = Cursors.Default;
        if (b == null)
        {
            (_result, OnSuccess) = (_a.Value, true);
            Close();
            return;
        }
        _error.SetText(b);
        _error.Skipped = false;
        LayoutPanel.Relayout(_error);
    }

    /// <summary>Null = canceled.</summary>
    public static string? Prompt(Control? owner, string title, string description, string field, bool twice, string button, Func<string, string?> validate)
    {
        using var o = new SecretDialog(title, description, field, twice, button, validate);
        return o.ShowOver(owner) ? o._result : null;
    }
}
