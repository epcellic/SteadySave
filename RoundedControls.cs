using System.Drawing.Drawing2D;

namespace CtrlSSaveAssistant;

internal sealed class SettingsCard : TableLayoutPanel
{
    internal SettingsCard()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Canvas);
        if (Width < 2 || Height < 2) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var outline = Theme.Round(new RectangleF(.5f, .5f, Width - 1, Height - 1), Theme.Px(15, DeviceDpi));
        using var fill = new SolidBrush(BackColor);
        using var line = new Pen(Theme.Line);
        g.FillPath(fill, outline);
        g.DrawPath(line, outline);
    }
}

internal enum ButtonAppearance { Standard, Primary, Quiet }

internal sealed class RoundedButton : Button
{
    private readonly ButtonAppearance _appearance;
    private bool _hover;
    private bool _pressed;

    internal RoundedButton(ButtonAppearance appearance = ButtonAppearance.Standard)
    {
        _appearance = appearance;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        BackColor = appearance == ButtonAppearance.Primary ? Theme.Accent : Theme.Surface;
        ForeColor = appearance == ButtonAppearance.Primary ? Color.White : Theme.Accent;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) _pressed = false; Invalidate(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) { _pressed = true; Invalidate(); } }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (e.KeyCode == Keys.Space) { _pressed = false; Invalidate(); } }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _pressed = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        bool primary = _appearance == ButtonAppearance.Primary;
        bool quiet = _appearance == ButtonAppearance.Quiet;
        g.Clear(quiet ? Theme.Surface : Parent?.BackColor ?? Theme.Canvas);
        if (Width < 3 || Height < 3) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool interactive = Enabled && Cursor == Cursors.Hand;
        Color color = !Enabled ? Theme.Line : interactive && _pressed ? (primary ? Color.FromArgb(12, 86, 71) : Theme.Line)
            : interactive && _hover ? (primary ? Color.FromArgb(24, 127, 104) : Theme.Selected) : BackColor;
        using var shape = Theme.Round(new RectangleF(.5f, .5f, Width - 1, Height - 1), Theme.Px(quiet ? 6 : 10, DeviceDpi));
        using var fill = new SolidBrush(color);
        g.FillPath(fill, shape);
        if (!quiet && !primary)
        {
            using var line = new Pen(Theme.Line);
            g.DrawPath(line, shape);
        }
        if (BackgroundImage is { } image)
        {
            float scale = Math.Min(Width / (float)image.Width, Height / (float)image.Height);
            var size = new SizeF(image.Width * scale, image.Height * scale);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(image, (Width - size.Width) / 2, (Height - size.Height) / 2, size.Width, size.Height);
        }
        if (Text.Length > 0)
        {
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.NoPrefix;
            if (TextAlign != ContentAlignment.MiddleLeft) flags |= TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? ForeColor : Theme.Muted, flags);
        }
        if (Focused && ShowFocusCues)
        {
            using var inset = Theme.Round(Rectangle.Inflate(ClientRectangle, -3, -3), Theme.Px(7, DeviceDpi));
            using var focus = new Pen(primary ? Color.White : Theme.Accent) { DashStyle = DashStyle.Dot };
            g.DrawPath(focus, inset);
        }
    }
}

// The native editor retains its keyboard, spinner, drop-down and accessibility behavior.
internal sealed class RoundedField : Panel
{
    private readonly Control _editor;

    internal RoundedField(Control editor)
    {
        _editor = editor;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        TabStop = false;
        BackColor = Theme.Surface;
        editor.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        editor.Margin = Padding.Empty;
        Controls.Add(editor);
        Anchor = AnchorStyles.Left | AnchorStyles.Right;
        Theme.SizeForDpi(this, dpi => Height = Theme.Px(30, dpi));
        Enter += (_, _) => Invalidate();
        Leave += (_, _) => Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_editor is null) return;
        int side = Theme.Px(8, DeviceDpi);
        _editor.SetBounds(side, (Height - _editor.Height) / 2, Math.Max(1, Width - 2 * side), _editor.Height);
        if (_editor is ComboBox)
        {
            int inset = Theme.Px(2, DeviceDpi);
            _editor.Region = new Region(Rectangle.Inflate(_editor.ClientRectangle, -inset, -inset));
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        if (Width < 2 || Height < 2) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = Theme.Round(new RectangleF(.5f, .5f, Width - 1, Height - 1), Theme.Px(9, DeviceDpi));
        using var fill = new SolidBrush(Theme.Surface);
        using var line = new Pen(ContainsFocus ? Theme.Accent : Color.FromArgb(190, 208, 203));
        g.FillPath(fill, shape);
        g.DrawPath(line, shape);
    }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _editor.Focus(); }
}
