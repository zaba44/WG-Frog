// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Ui;

internal sealed class TextLabel : Control, ISkippable
{
    private readonly int _weight;
    private readonly float _px;
    private Color _color;

    /// <summary>One line with an ellipsis instead of wrapping.</summary>
    public bool Ellipsis;
    private bool _skipped;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Skipped
    {
        get => _skipped;
        set { if (_skipped == value) return; _skipped = value; Visible = !value; LayoutPanel.Relayout(this); }
    }

    public TextLabel(string text, float px = 14, int weight = 0, Color? color = null)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        (_px, _weight, _color) = (px, weight, color ?? Ink);
        Text = text;
        AccessibleRole = AccessibleRole.StaticText;
    }

    public void SetText(string text, Color? color = null)
    {
        if (color is { } k && k != _color) { _color = k; Invalidate(); }
        if (Text == text) return;
        Text = text;
        Invalidate();
        LayoutPanel.Relayout(this);
    }

    public override Size GetPreferredSize(Size available)
    {
        Size r = MeasureString(Text.Length == 0 ? " " : Text, F(_px, _weight));
        if (Ellipsis || available.Width <= 0 || r.Width <= available.Width && !Text.Contains('\n')) return r;
        return TextRenderer.MeasureText(Text, F(_px, _weight), new Size(available.Width, int.MaxValue), Wrapped);
    }

    /// <summary>Breaks also a word longer than the line. A long path would otherwise be cut off together with the text below it.</summary>
    private const TextFormatFlags Wrapped = WrappedText | TextFormatFlags.TextBoxControl;

    protected override void OnPaint(PaintEventArgs e) => DrawString(e.Graphics, Text, F(_px, _weight), _color, ClientRectangle, Ellipsis ? SingleLine : Wrapped);
}

internal enum ButtonKind { Normal, Primary, Flat, Support, Filter }

/// <summary>A regular Windows button (keyboard, screen readers) that only paints itself.</summary>
internal sealed class ActionButton : Button
{
    private readonly ButtonKind _kind;
    private Glyph? _icon;
    private bool _hover, _selected;

    public ActionButton(string text, Action onClick, ButtonKind kind = ButtonKind.Normal, Glyph? icon = null)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
        (_kind, _icon) = (kind, icon);
        Text = text;
        UseMnemonic = false;
        Cursor = Cursors.Hand;
        Click += (_, _) => onClick();
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool IsSelected
    {
        set
        {
            if (_selected == value) return;
            _selected = value;
            if (_kind == ButtonKind.Filter) AccessibleDescription = value ? T("wybrany", "selected") : "";
            Invalidate();
        }
    }

    public void SetText(string text)
    {
        if (Text == text) return;
        Text = text;
        LayoutPanel.Relayout(this);
    }

    private Font ButtonFont => F(_kind == ButtonKind.Filter ? 13 : 14, 1);

    public override Size GetPreferredSize(Size available)
    {
        int text = Text.Length == 0 ? 0 : MeasureString(Text, ButtonFont).Width, icon = _icon == null ? 0 : S(18) + (text > 0 ? S(8) : 0);
        return new Size(text + icon + 2 * S(_kind switch { ButtonKind.Flat => 7, ButtonKind.Filter => 9, _ => 12 }), S(_kind == ButtonKind.Filter ? 28 : 34));
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { _hover = false; Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Backdrop);
        bool owner = _hover && Enabled;
        (Color? back, Color? outline, Color text) = _kind switch
        {
            ButtonKind.Primary => ((Color?)(owner ? PrimaryHover : Primary), (Color?)null, Color.White),
            ButtonKind.Flat => (owner ? Highlight : null, null, owner || _selected ? Accent : Ink),
            ButtonKind.Support => (owner ? Color.FromArgb(0x11, 0x67, 0x43) : GoodBackdrop, null, owner ? Color.White : Good),
            ButtonKind.Filter => (_selected || owner ? Highlight : Surface, _selected ? Accent : Outline, _selected || owner ? Accent : Muted),
            _ => (owner ? Highlight : Surface, Outline, owner ? Accent : Ink),
        };
        if (!Enabled)
        {
            text = Muted;
            if (_kind == ButtonKind.Primary) (back, outline) = (Backdrop, Outline);
        }
        if (Focused && ShowFocusCues) outline = Accent;
        DrawBox(g, ClientRectangle, 7, back, outline, Focused && ShowFocusCues ? 2 * DpiScale : 1);
        int width = Text.Length == 0 ? 0 : MeasureString(Text, ButtonFont).Width, ik = _icon == null ? 0 : S(18), gap = ik > 0 && width > 0 ? S(8) : 0;
        int x = (Width - width - ik - gap) / 2;
        if (_icon is { } i) DrawGlyph(g, i, new RectangleF(x, (Height - ik) / 2f, ik, ik), text);
        if (width > 0) DrawString(g, Text, ButtonFont, text, new Rectangle(x + ik + gap, 0, Math.Min(width, Width - x - ik - gap), Height));
    }
}

/// <summary>Shared drawing of check boxes and options.</summary>
file static class CheckMark
{
    public static Size Measure(string t, Size available)
    {
        int left = S(25), width = available.Width > left ? available.Width - left : int.MaxValue;
        Size r = TextRenderer.MeasureText(t, F(14), new Size(width, int.MaxValue), WrappedText);
        return new Size(r.Width + left, Math.Max(r.Height, S(22)));
    }

    public static void Draw(Graphics g, ButtonBase c, bool isChecked, bool round, bool focused)
    {
        g.Clear(c.Parent?.BackColor ?? Backdrop);
        int b = S(16), line = MeasureString("X", F(14)).Height, height = Math.Max(line, S(22));
        var r = new Rectangle(0, (height - b) / 2, b, b);
        float radius = round ? 8 : 4;
        Color back = isChecked ? c.Enabled ? Primary : Track : Surface;
        DrawBox(g, r, radius, back, focused ? Accent : isChecked ? back : Muted, focused ? 2 * DpiScale : 1);
        if (isChecked && round)
        {
            int k = S(7);
            DrawBox(g, new Rectangle(r.X + (b - k) / 2, r.Y + (b - k) / 2, k, k), 4, Color.White);
        }
        else if (isChecked) DrawGlyph(g, Glyph.Check, new RectangleF(r.X + b * 0.2f, r.Y + b * 0.2f, b * 0.6f, b * 0.6f), Color.White, 4);
        DrawString(g, c.Text, F(14), c.Enabled ? Ink : Muted, new Rectangle(S(25), Math.Max(0, (height - line) / 2), c.Width - S(25), c.Height), WrappedText);
    }
}

internal sealed class CheckOption : CheckBox
{
    public CheckOption(string text, bool isChecked)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        (Text, Checked, Cursor, UseMnemonic) = (text, isChecked, Cursors.Hand, false);
    }

    public override Size GetPreferredSize(Size available) => CheckMark.Measure(Text, available);
    protected override void OnPaint(PaintEventArgs e) => CheckMark.Draw(e.Graphics, this, Checked, false, Focused && ShowFocusCues);
}

internal sealed class OptionButton : RadioButton
{
    public OptionButton(string text, bool isChecked = false)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        (Text, Checked, Cursor, UseMnemonic) = (text, isChecked, Cursors.Hand, false);
    }

    public override Size GetPreferredSize(Size available) => CheckMark.Measure(Text, available);
    protected override void OnPaint(PaintEventArgs e) => CheckMark.Draw(e.Graphics, this, Checked, true, Focused && ShowFocusCues);
}

/// <summary>The tunnel switch. It never moves on its own: it shows a state decided by the window.</summary>
internal sealed class ToggleSwitch : CheckBox
{
    public ToggleSwitch(string description, Action onClick)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
        (AutoCheck, AccessibleName, Cursor) = (false, description, Cursors.Hand);
        Click += (_, _) => onClick();
    }

    public Color BackdropColor;
    public override Size GetPreferredSize(Size available) => new(S(38), S(22));

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackdropColor);
        DrawBox(g, ClientRectangle, 11, Checked ? Primary : Track, Focused && ShowFocusCues ? Accent : null, 2 * DpiScale);
        int k = Height - 2 * S(3);
        DrawBox(g, new Rectangle(Checked ? Width - k - S(3) : S(3), S(3), k, k), 11, Color.White);
    }
}

/// <summary>A text field in a rounded frame. Inside is a regular TextBox, so selection, the clipboard and input methods work.</summary>
internal sealed class TextField : Panel
{
    private readonly int _lines;
    private readonly string _placeholder;
    private bool _scrollBarPending;
    public readonly TextBox Inner;

    /// <summary>The field contains keys, so text copied with the keyboard or the menu also skips the clipboard history.</summary>
    public bool IsSecret;

    /// <param name="lines">0 = one line to type in, more = a multiline field with that many lines.</param>
    public TextField(string text, int lines = 0, bool readOnly = false, string placeholder = "")
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        (_lines, _placeholder) = (lines, placeholder);
        Cursor = Cursors.IBeam;
        Inner = new InnerTextBox(this)
        {
            BorderStyle = BorderStyle.None, Multiline = lines > 0, ReadOnly = readOnly, WordWrap = true, AcceptsReturn = lines > 0, MaxLength = 0,
            Font = lines > 0 ? F(13, 3) : F(14), ForeColor = Ink, BackColor = lines > 0 ? Backdrop : Surface, Text = text,
        };
        if (lines > 0)
        {
            StyleScrollBars(Inner);
            Inner.TextChanged += (_, _) => UpdateScrollBar();
            Inner.HandleCreated += (_, _) => { _scrollBarPending = false; UpdateScrollBar(); };
        }
        BackColor = Inner.BackColor;
        Controls.Add(Inner);
        Inner.GotFocus += (_, _) => Invalidate();
        Inner.LostFocus += (_, _) => Invalidate();
        Click += (_, _) => Inner.Focus();
    }

    /// <summary>The placeholder is drawn by hand: the system one has no color setting, so it is unreadable in the dark theme.</summary>
    private sealed class InnerTextBox(TextField field) : TextBox
    {
        protected override void WndProc(ref Message m)
        {
            const int WM_CUT = 0x300, WM_COPY = 0x301;   // Ctrl+C, Ctrl+X, Ctrl+Insert, Shift+Delete and the right-click menu all end up here
            if (field.IsSecret && (m.Msg is WM_CUT or WM_COPY))
            {
                if (SelectionLength == 0) return;
                try { CopySecret(SelectedText); }
                catch (System.Runtime.InteropServices.ExternalException) { System.Media.SystemSounds.Beep.Play(); return; }   // clipboard busy: nothing disappears from the field
                if (m.Msg == WM_CUT && !ReadOnly) Paste("");   // this keeps Ctrl+Z working
                return;
            }
            base.WndProc(ref m);
            if (m.Msg != 0x000F || TextLength > 0 || field._placeholder.Length == 0) return;
            using Graphics g = Graphics.FromHwnd(Handle);
            DrawString(g, field._placeholder, Font, Muted, ClientRectangle, WrappedText);
        }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (k == (Keys.Control | Keys.A)) { SelectAll(); return true; }
            return base.ProcessCmdKey(ref m, k);
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Value { get => Inner.Text; set => Inner.Text = value; }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        BackColor = Inner.BackColor = Enabled && _lines == 0 ? Surface : Backdrop;
        Invalidate();
    }

    /// <summary>
    /// The scroll bar appears only when the text does not fit. Delayed, because changing it recreates the field, and doing that
    /// during its creation throws an exception (returning to the list with the details expanded used to close the program).
    /// </summary>
    private void UpdateScrollBar()
    {
        if (_lines == 0 || _scrollBarPending || !Inner.IsHandleCreated) return;
        _scrollBarPending = true;
        Inner.BeginInvoke(() =>
        {
            _scrollBarPending = false;
            if (!Inner.IsHandleCreated) return;
            ScrollBars s = Inner.GetLineFromCharIndex(Inner.TextLength) + 1 > Inner.Height / Inner.Font.Height ? ScrollBars.Vertical : ScrollBars.None;
            if (Inner.ScrollBars != s) Inner.ScrollBars = s;
        });
    }

    public override Size GetPreferredSize(Size available) => new(available.Width > 0 ? available.Width : S(160), _lines == 0 ? S(36) : Inner.Font.Height * _lines + S(22));

    protected override void OnLayout(LayoutEventArgs e)
    {
        int x = S(12), h = _lines == 0 ? Inner.PreferredHeight : Height - S(16);
        Inner.SetBounds(x, _lines == 0 ? (Height - h) / 2 : S(8), Width - x - S(_lines == 0 ? 12 : 5), h);
        UpdateScrollBar();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Backdrop);
        bool f = Inner.Focused && !Inner.ReadOnly;
        DrawBox(e.Graphics, ClientRectangle, 7, BackColor, f ? Accent : Outline, f ? 2 * DpiScale : 1);
    }
}

/// <summary>A colored state badge: icon and text, so color is not the only information.</summary>
internal static class StateBadge
{
    public static int Width(string text, float px = 13) => MeasureString(text, F(px, 1)).Width + S(18 + 5 + 12);

    public static int Draw(Graphics g, Glyph i, string text, Color color, Color back, int x, int y, int height, int atMost, float px = 13)
    {
        int w = Math.Min(Width(text, px), atMost), b = S(16);
        DrawBox(g, new Rectangle(x, y, w, height), 6, back);
        DrawGlyph(g, i, new RectangleF(x + S(6), y + (height - b) / 2f, b, b), color);
        DrawString(g, text, F(px, 1), color, new Rectangle(x + S(6) + b + S(5), y, w - b - S(17), height));
        return x + w;
    }
}
