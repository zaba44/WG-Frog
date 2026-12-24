// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Ui;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>A short question or message in the program's style (the system MessageBox has no dark theme).</summary>
internal sealed class QuestionDialog : Form
{
    private static QuestionDialog? _open;
    private int _choice = -1;

    private QuestionDialog(string text, string[] buttons, bool warning)
    {
        Text = "WG-Frog";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowIcon = ShowInTaskbar = false;
        BackColor = Surface;
        KeyPreview = true;
        var row = new RowLayout([new Spacer(), .. buttons.Select((p, i) => new ActionButton(p, () => { _choice = i; Close(); }, i == buttons.Length - 1 ? ButtonKind.Primary : ButtonKind.Normal))]);
        var content = new StackLayout(new TextLabel(text, 14), row) { Gap = 20, Padding = new Padding(S(warning ? 64 : 20), S(20), S(20), S(16)), Dock = DockStyle.Fill };
        if (warning) content.Paint += (_, e) => DrawGlyph(e.Graphics, Glyph.Warning, new RectangleF(S(20), S(20), S(28), S(28)), Warn);
        Controls.Add(content);
        int w = S(470);
        ClientSize = new Size(w, content.GetPreferredSize(new Size(w, 0)).Height);
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Load += (_, _) => StyleTitleBar(this);
        // Enter chooses what does no harm: the first button when there are two.
        Shown += (_, _) => row.Controls[1].Focus();
    }

    /// <summary>Lock: a question asked before it is no longer valid.</summary>
    public static void CloseOpen() => _open?.Close();

    /// <summary>The button number, or -1 after closing. The last button is the one that does something, so the first one has the focus.</summary>
    public static int Ask(Control? owner, string text, bool warning, params string[] buttons)
    {
        if (_open != null)
        {
            _open.Activate();   // first answer what is already on the screen (for example "Exit" clicked from the tray icon)
            return -1;
        }
        using var p = new QuestionDialog(text, buttons, warning);
        _open = p;
        try { return p.ShowOver(owner); }
        finally { _open = null; }
    }

    private int ShowOver(Control? owner)
    {
        Form? f = owner?.FindForm();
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
        return _choice;
    }

    public static bool Confirm(Control? owner, string text, string yes, bool warning = false) => Ask(owner, text, warning, T("Anuluj", "Cancel"), yes) == 1;
    public static void ShowWarning(Control? owner, string text) => Ask(owner, text, true, "OK");
}
