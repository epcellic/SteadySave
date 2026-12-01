using System.Drawing.Drawing2D;

namespace CtrlSSaveAssistant;

internal static class Theme
{
    internal static readonly Color Canvas = Color.FromArgb(240, 246, 245);
    internal static readonly Color Surface = Color.White;
    internal static readonly Color Ink = Color.FromArgb(24, 49, 49);
    internal static readonly Color Muted = Color.FromArgb(78, 103, 101);
    internal static readonly Color Accent = Color.FromArgb(17, 113, 92);
    internal static readonly Color Mint = Color.FromArgb(83, 228, 182);
    internal static readonly Color Selected = Color.FromArgb(218, 241, 233);
    internal static readonly Color Line = Color.FromArgb(221, 234, 230);
    internal static readonly Color Rail = Color.FromArgb(23, 47, 48);
    internal static readonly Color RailSelected = Color.FromArgb(43, 78, 74);

    internal static bool Motion => SystemInformation.IsMenuAnimationEnabled;
    internal static int Px(int value, int dpi) => (int)Math.Round(value * dpi / 96d);
    internal static double Ease(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);
    internal static Color Mix(Color a, Color b, double ratio) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * Math.Clamp(ratio, 0, 1)),
        (int)(a.G + (b.G - a.G) * Math.Clamp(ratio, 0, 1)),
        (int)(a.B + (b.B - a.B) * Math.Clamp(ratio, 0, 1)));

    internal static GraphicsPath Round(RectangleF area, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(area.Width, area.Height));
        if (d <= 0)
        {
            path.AddRectangle(area);
            return path;
        }
        path.AddArc(area.Left, area.Top, d, d, 180, 90);
        path.AddArc(area.Right - d, area.Top, d, d, 270, 90);
        path.AddArc(area.Right - d, area.Bottom - d, d, d, 0, 90);
        path.AddArc(area.Left, area.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void Switch(Graphics g, Rectangle bounds, double value, bool enabled)
    {
        SmoothingMode previous = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var track = Round(bounds, bounds.Height / 2f);
        using var trackBrush = new SolidBrush(enabled ? Mix(Color.FromArgb(200, 216, 213), Accent, value) : Line);
        g.FillPath(trackBrush, track);
        float padding = bounds.Height / 7f;
        float diameter = bounds.Height - 2 * padding;
        float left = bounds.Left + padding + (bounds.Width - diameter - 2 * padding) * (float)value;
        using var thumb = new SolidBrush(enabled ? Color.White : Color.FromArgb(248, 251, 250));
        g.FillEllipse(thumb, left, bounds.Top + padding, diameter, diameter);
        g.SmoothingMode = previous;
    }
}

internal sealed class SlidingSwitch : CheckBox
{
    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 16 };
    private double _position;
    private double _from;
    private long _started;

    internal SlidingSwitch(string label, bool isOn)
    {
        Text = label;
        AccessibleName = label;
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        AutoSize = false;
        Margin = Padding.Empty;
        Cursor = Cursors.Hand;
        Checked = isOn;
        _position = isOn ? 1 : 0;
        _animation.Tick += (_, _) =>
        {
            double elapsed = (Environment.TickCount64 - _started) / 145d;
            _position = _from + ((Checked ? 1 : 0) - _from) * Theme.Ease(elapsed);
            if (elapsed >= 1)
                _animation.Stop();
            Invalidate();
        };
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        if (Visible && IsHandleCreated && Theme.Motion)
        {
            _from = _position;
            _started = Environment.TickCount64;
            _animation.Start();
        }
        else
        {
            _animation.Stop();
            _position = Checked ? 1 : 0;
        }
        Invalidate();
        base.OnCheckedChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // The native CheckBox background is skipped for this owner-painted control.
        // Clear every frame before writing text to the shared paint buffer.
        using var background = new SolidBrush(BackColor);
        e.Graphics.FillRectangle(background, ClientRectangle);
        int width = Theme.Px(38, DeviceDpi);
        int height = Theme.Px(21, DeviceDpi);
        var track = new Rectangle(ClientSize.Width - width - Theme.Px(4, DeviceDpi),
            (ClientSize.Height - height) / 2, width, height);
        var label = new Rectangle(0, 0, Math.Max(0, track.Left - Theme.Px(8, DeviceDpi)), ClientSize.Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, label, Enabled ? ForeColor : Theme.Muted,
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        Theme.Switch(e.Graphics, track, _position, Enabled);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(track, Theme.Px(3, DeviceDpi), Theme.Px(3, DeviceDpi)));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _animation.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class RulesGrid : DataGridView
{
    private readonly Dictionary<(int Column, int Row), long> _motions = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };

    internal RulesGrid()
    {
        DoubleBuffered = true;
        _timer.Tick += (_, _) =>
        {
            long now = Environment.TickCount64;
            foreach (var (key, started) in _motions.ToArray())
            {
                if (now - started >= 150)
                    _motions.Remove(key);
                if (key.Row < Rows.Count)
                    InvalidateCell(key.Column, key.Row);
            }
            if (_motions.Count == 0)
                _timer.Stop();
        };
    }

    internal void Animate(int col, int row)
    {
        if (!Theme.Motion)
            return;
        _motions[(col, row)] = Environment.TickCount64;
        _timer.Start();
    }

    internal void ResetMotions()
    {
        _motions.Clear();
        _timer.Stop();
    }

    internal double ValueFor(int col, int row, bool on)
    {
        if (!_motions.TryGetValue((col, row), out long started))
            return on ? 1 : 0;
        double progress = Theme.Ease((Environment.TickCount64 - started) / 150d);
        return on ? progress : 1 - progress;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _timer.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class SwitchCell : DataGridViewCheckBoxCell
{
    protected override Rectangle GetContentBounds(Graphics graphics, DataGridViewCellStyle cellStyle, int rowIndex)
    {
        if (DataGridView is null || rowIndex < 0 || ColumnIndex < 0)
            return Rectangle.Empty;
        return TrackBounds(new Rectangle(Point.Empty, GetSize(rowIndex)), DataGridView.DeviceDpi);
    }

    protected override void Paint(Graphics graphics, Rectangle clipBounds, Rectangle cellBounds,
        int rowIndex, DataGridViewElementStates state, object? value, object? formattedValue, string? errorText,
        DataGridViewCellStyle style, DataGridViewAdvancedBorderStyle borderStyle, DataGridViewPaintParts parts)
    {
        base.Paint(graphics, clipBounds, cellBounds, rowIndex, state, value, formattedValue, errorText,
            style, borderStyle, parts & ~DataGridViewPaintParts.ContentForeground);
        if ((parts & DataGridViewPaintParts.ContentForeground) == 0)
            return;

        bool on = formattedValue is true;
        double position = DataGridView is RulesGrid grid ? grid.ValueFor(ColumnIndex, rowIndex, on) : (on ? 1 : 0);
        Theme.Switch(graphics, TrackBounds(cellBounds, DataGridView?.DeviceDpi ?? 96), position,
            (state & DataGridViewElementStates.ReadOnly) == 0);
    }

    private static Rectangle TrackBounds(Rectangle cell, int dpi)
    {
        int width = Theme.Px(34, dpi);
        int height = Theme.Px(18, dpi);
        return new Rectangle(cell.Left + (cell.Width - width) / 2, cell.Top + (cell.Height - height) / 2,
            width, height);
    }
}

internal sealed class NavigationRail : Panel
{
    private readonly NavItem _home;
    private readonly NavItem _apps;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private long _started;
    private long _leaveAt;
    private int _from;
    private bool _expanded;

    internal NavigationRail(Action<bool> selectPage)
    {
        BackColor = Theme.Rail;
        Margin = Padding.Empty;
        _home = new NavItem("主页", home: true);
        _apps = new NavItem("进程与规则", home: false);
        Controls.AddRange([_home, _apps]);
        _home.Click += (_, _) => selectPage(false);
        _apps.Click += (_, _) => selectPage(true);
        foreach (Control child in new Control[] { this, _home, _apps })
        {
            child.MouseEnter += (_, _) => Open();
            child.MouseLeave += (_, _) =>
            {
                _leaveAt = Environment.TickCount64 + 140;
                _timer.Start();
            };
        }

        _timer.Tick += (_, _) => Step();
        Resize += (_, _) => LayoutItems();
        DpiChangedAfterParent += (_, _) => { Width = TargetWidth; LayoutItems(); };
        Width = CollapsedWidth;
    }

    internal int CollapsedWidth => Theme.Px(64, DeviceDpi);
    private int TargetWidth => _expanded ? Theme.Px(184, DeviceDpi) : CollapsedWidth;

    internal void SetPage(bool apps)
    {
        _home.SetSelected(!apps);
        _apps.SetSelected(apps);
    }

    private void Open()
    {
        _leaveAt = 0;
        SetExpanded(true);
    }

    private void SetExpanded(bool expanded)
    {
        if (_expanded == expanded)
            return;
        _expanded = expanded;
        _started = Environment.TickCount64;
        _from = Width;
        if (Theme.Motion)
            _timer.Start();
        else
            Width = TargetWidth;
    }

    private void Step()
    {
        long now = Environment.TickCount64;
        if (_leaveAt != 0 && now >= _leaveAt)
        {
            _leaveAt = 0;
            if (!RectangleToScreen(ClientRectangle).Contains(MousePosition))
                SetExpanded(false);
        }
        if (Width != TargetWidth)
        {
            double t = (now - _started) / 175d;
            Width = t >= 1 ? TargetWidth : _from + (int)Math.Round((TargetWidth - _from) * Theme.Ease(t));
        }
        if (_leaveAt == 0 && Width == TargetWidth)
            _timer.Stop();
    }

    private void LayoutItems()
    {
        int margin = Theme.Px(7, DeviceDpi);
        int height = Theme.Px(45, DeviceDpi);
        _home.SetBounds(margin, Theme.Px(25, DeviceDpi), Math.Max(1, Width - 2 * margin), height);
        _apps.SetBounds(margin, Theme.Px(80, DeviceDpi), Math.Max(1, Width - 2 * margin), height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _timer.Dispose();
        base.Dispose(disposing);
    }

    private sealed class NavItem : Button
    {
        private readonly bool _home;
        private bool _selected;
        private bool _hover;

        internal NavItem(string label, bool home)
        {
            Text = label;
            AccessibleName = label;
            _home = home;
            Cursor = Cursors.Hand;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = Theme.Rail;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            MouseEnter += (_, _) => { _hover = true; Invalidate(); };
            MouseLeave += (_, _) => { _hover = false; Invalidate(); };
        }

        internal void SetSelected(bool selected)
        {
            _selected = selected;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            float s = DeviceDpi / 96f;
            var graphics = e.Graphics;
            graphics.Clear(Theme.Rail);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (_selected || _hover)
            {
                using var surface = Theme.Round(new RectangleF(1, 1, Width - 2, Height - 2), 12 * s);
                using var brush = new SolidBrush(_selected ? Theme.RailSelected : Color.FromArgb(33, 62, 61));
                graphics.FillPath(brush, surface);
            }
            graphics.TranslateTransform(14 * s, (Height - 20 * s) / 2);
            graphics.ScaleTransform(s, s);
            using (var pen = new Pen(_selected ? Theme.Mint : Color.FromArgb(211, 237, 228), 1.7f)
            {
                LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round
            })
            {
                if (_home)
                {
                    graphics.DrawLines(pen, [new Point(1, 9), new Point(10, 2), new Point(19, 9)]);
                    graphics.DrawLines(pen, [new Point(4, 8), new Point(4, 18), new Point(16, 18), new Point(16, 8)]);
                    graphics.DrawLines(pen, [new Point(8, 18), new Point(8, 12), new Point(12, 12), new Point(12, 18)]);
                }
                else
                {
                    foreach (int y in new[] { 5, 10, 15 })
                    {
                        graphics.DrawLine(pen, 2, y, 18, y);
                        int x = y == 10 ? 13 : 7;
                        graphics.DrawLine(pen, x, y - 2, x, y + 2);
                    }
                }
            }
            graphics.ResetTransform();
            int left = Theme.Px(45, DeviceDpi);
            if (Width >= Theme.Px(86, DeviceDpi))
                TextRenderer.DrawText(graphics, Text, Font, new Rectangle(left, 0, Width - left - 3, Height),
                    _selected ? Color.White : Color.FromArgb(211, 237, 228),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(ClientRectangle, -3, -3), Color.White, Theme.Rail);
        }
    }
}
