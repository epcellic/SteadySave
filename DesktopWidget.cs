using System.Drawing.Drawing2D;

namespace CtrlSSaveAssistant;

internal enum DockEdge { None, Left, Right, Top, Bottom }

internal sealed class AppIconCache : IDisposable
{
    private readonly Dictionary<string, Bitmap?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<Bitmap?>> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _readers = new(2);
    private bool _disposed;

    internal async Task<Bitmap?> FindAsync(string path)
    {
        if (_disposed || path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        if (_icons.TryGetValue(path, out var cached)) return cached;
        if (_pending.TryGetValue(path, out var loading)) return await loading;
        var task = ReadInBackground(path);
        _pending.Add(path, task);
        try { return await task; }
        finally { _pending.Remove(path); }
    }

    internal Bitmap? ForDisplay(string? path)
    {
        if (path is null || _disposed) return null;
        if (_icons.TryGetValue(path, out var icon)) return icon;
        if (!_pending.ContainsKey(path)) _ = FindAsync(path);
        return null;
    }

    private async Task<Bitmap?> ReadInBackground(string path)
    {
        await _readers.WaitAsync();
        try
        {
            if (_disposed) return null;
            var icon = await Task.Run(() => Extract(path));
            if (!_disposed) return _icons[path] = icon;
            icon?.Dispose();
            return null;
        }
        finally { _readers.Release(); }
    }

    internal static Bitmap? Extract(string path)
    {
        try
        {
            using var icon = Icon.ExtractIcon(path, 0, 96) ?? Icon.ExtractAssociatedIcon(path);
            return icon?.ToBitmap();
        }
        catch (Exception failure) when (failure is ArgumentException or IOException or UnauthorizedAccessException or
            System.Runtime.InteropServices.ExternalException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var icon in _icons.Values)
            icon?.Dispose();
        _icons.Clear();
    }
}

internal sealed class SaveOrb : PassiveWindow
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Action _persist;
    private readonly ToolTip _hint = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private Rectangle _workArea;
    private Rectangle _visibleScreen;
    private Point _position;
    private Point _drawOffset;
    private Point? _press;
    private Point _dragOffset;
    private bool _positioned;
    private bool _dragging;
    private bool _clickCanSave;
    private bool _peek;
    private long _leaveAt;
    private long _startAt;
    private long _flashAt;
    private double _revealed = 1;
    private double _from = 1;
    private double _to = 1;
    private int _diameter;
    private DockEdge _edge;
    private Bitmap? _icon;
    private string? _appName;
    private double? _progress;
    private LayeredSurface? _surface;
    private bool _shaping;
    private bool _useRegion;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            if (!_useRegion) parameters.ExStyle |= 0x00080000; // WS_EX_LAYERED
            return parameters;
        }
    }

    internal SaveOrb(AppSettings settings, Action save, Action persist, Action showSettings)
    {
        _settings = settings;
        _save = save;
        _persist = persist;
        Text = "悬浮保存球";
        Cursor = Cursors.Hand;
        AccessibleName = "悬浮保存球";
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        _hint.SetToolTip(this, "发送 Ctrl+S · 可拖到屏幕边缘");
        ContextMenuStrip = new ContextMenuStrip();
        ContextMenuStrip.Items.Add("打开设置", null, (_, _) => showSettings());
        ContextMenuStrip.Closed += (_, _) => ScheduleTuck();
        _timer.Tick += (_, _) => Animate();
    }

    internal Rectangle? PopupAnchor => Visible ? new Rectangle(_position, new Size(_diameter, _diameter)) : null;

    internal void ApplySettings()
    {
        if (!_settings.ShowFloating)
        {
            _timer.Stop();
            Hide();
            return;
        }

        TopMost = _settings.FloatingTopmost;
        if (_useRegion) Opacity = _settings.FloatingOpacity / 100d;
        _diameter = Theme.Px(_settings.FloatingWidth, DeviceDpi);

        if (!_positioned)
        {
            _workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
            _position = _settings.FloatingX is int x && _settings.FloatingY is int y
                ? new Point(x, y)
                : new Point(_workArea.Right - _diameter - 24, _workArea.Top + 38);
            _workArea = Screen.FromPoint(_position).WorkingArea;
            _edge = _settings.FloatingDock;
            _positioned = true;
        }
        else
        {
            _workArea = Screen.FromPoint(_position).WorkingArea;
        }
        if (!_settings.DockAtEdge)
            _edge = DockEdge.None;
        if (_edge == DockEdge.None && _settings.DockAtEdge && _settings.FloatingX.HasValue)
            _edge = NearestEdge();
        SetAnchor(_position);
        _revealed = _to = WantsReveal() ? 1 : 0;
        _from = _revealed;
        SetVisibleShape();
        Show();
        PresentFrame();
    }

    internal void SetDisplay(Bitmap? icon, string? name, double? progress)
    {
        bool iconChanged = !ReferenceEquals(_icon, icon);
        _icon = icon;
        if (!string.Equals(_appName, name, StringComparison.Ordinal))
        {
            _appName = name;
            _hint.SetToolTip(this, name is null ? "发送 Ctrl+S · 可拖到屏幕边缘" : $"{name} · 点击发送 Ctrl+S");
        }
        bool progressChanged = progress.HasValue != _progress.HasValue ||
            Math.Abs(progress.GetValueOrDefault() - _progress.GetValueOrDefault()) * 360 >= 0.6;
        if (progressChanged)
            _progress = progress;
        if (Visible && (iconChanged || progressChanged))
            PresentFrame();
    }

    internal void Peek(bool show)
    {
        if (_peek == show)
            return;
        _peek = show;
        if (Visible)
            Aim(WantsReveal() ? 1 : 0);
    }

    internal void Flash()
    {
        if (!Visible || !Theme.Motion)
            return;
        _flashAt = Environment.TickCount64;
        _timer.Start();
        PresentFrame();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _leaveAt = 0;
        Aim(1);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        ScheduleTuck();
    }

    private void ScheduleTuck()
    {
        if (_edge == DockEdge.None || !Visible)
            return;
        _leaveAt = Environment.TickCount64 + 350;
        _timer.Start();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
            return;
        _press = Cursor.Position;
        _clickCanSave = _revealed >= 0.80;
        _dragOffset = new Point(_press.Value.X - _position.X, _press.Value.Y - _position.Y);
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_press is not Point origin || (e.Button & MouseButtons.Left) == 0)
            return;
        Point cursor = Cursor.Position;
        if (!_dragging && Math.Abs(cursor.X - origin.X) + Math.Abs(cursor.Y - origin.Y) < Theme.Px(6, DeviceDpi))
            return;
        _dragging = true;
        _edge = DockEdge.None;
        _revealed = _to = 1;
        _workArea = Screen.FromPoint(cursor).WorkingArea;
        SetAnchor(new Point(cursor.X - _dragOffset.X, cursor.Y - _dragOffset.Y));
        SetVisibleShape();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || _press is null)
            return;
        bool dragged = _dragging;
        _press = null;
        _dragging = false;
        Capture = false;
        if (dragged)
        {
            _edge = _settings.DockAtEdge ? NearestEdge() : DockEdge.None;
            SetAnchor(_position);
            SetVisibleShape();
            _settings.FloatingX = _position.X;
            _settings.FloatingY = _position.Y;
            _settings.FloatingDock = _edge;
            _persist();
            ScheduleTuck();
        }
        else if (_clickCanSave)
        {
            _save();
        }
        else
        {
            Aim(1);
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && _press.HasValue)
        {
            _press = null;
            _dragging = false;
            ScheduleTuck();
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        e.Cancel = true;
        base.OnDpiChanged(e);
        if (!Visible)
            return;
        _diameter = Theme.Px(_settings.FloatingWidth, e.DeviceDpiNew);
        SetAnchor(_position);
        SetVisibleShape();
    }

    private bool WantsReveal() => _edge == DockEdge.None || _peek || _press.HasValue ||
        ContextMenuStrip?.Visible == true || (Visible && _visibleScreen.Contains(Cursor.Position));

    private void Aim(double show)
    {
        if (_to == show)
            return;
        _from = _revealed;
        _to = show;
        _startAt = Environment.TickCount64;
        if (Theme.Motion)
            _timer.Start();
        else
        {
            _revealed = show;
            SetVisibleShape();
        }
    }

    private void Animate()
    {
        long now = Environment.TickCount64;
        if (_leaveAt != 0 && now >= _leaveAt)
        {
            _leaveAt = 0;
            Aim(WantsReveal() ? 1 : 0);
        }
        if (_revealed != _to)
        {
            double elapsed = (now - _startAt) / 205d;
            _revealed = elapsed >= 1 ? _to : _from + (_to - _from) * Theme.Ease(elapsed);
            SetVisibleShape();
        }
        if (_flashAt != 0)
        {
            if (now - _flashAt > 760)
                _flashAt = 0;
            PresentFrame();
        }
        if (_revealed == _to && _leaveAt == 0 && _flashAt == 0)
            _timer.Stop();
    }

    private DockEdge NearestEdge()
    {
        var edgeDistances = new (DockEdge Edge, int Gap)[]
        {
            (DockEdge.Left, Math.Abs(_position.X - _workArea.Left)),
            (DockEdge.Right, Math.Abs(_workArea.Right - _position.X - _diameter)),
            (DockEdge.Top, Math.Abs(_position.Y - _workArea.Top)),
            (DockEdge.Bottom, Math.Abs(_workArea.Bottom - _position.Y - _diameter))
        };
        var nearest = edgeDistances.MinBy(item => item.Gap);
        return nearest.Gap <= Theme.Px(17, DeviceDpi) ? nearest.Edge : DockEdge.None;
    }

    private void SetAnchor(Point position)
    {
        int right = Math.Max(_workArea.Left, _workArea.Right - _diameter);
        int bottom = Math.Max(_workArea.Top, _workArea.Bottom - _diameter);
        int x = Math.Clamp(position.X, _workArea.Left, right);
        int y = Math.Clamp(position.Y, _workArea.Top, bottom);
        if (_edge == DockEdge.Left) x = _workArea.Left;
        if (_edge == DockEdge.Right) x = right;
        if (_edge == DockEdge.Top) y = _workArea.Top;
        if (_edge == DockEdge.Bottom) y = bottom;
        _position = new Point(x, y);
    }

    private void SetVisibleShape()
    {
        int visibleAtEdge = Math.Min(Theme.Px(13, DeviceDpi), _diameter);
        int depth = (int)Math.Round((_diameter - visibleAtEdge) * (1 - _revealed));
        Point translated = _edge switch
        {
            DockEdge.Left => _position with { X = _position.X - depth },
            DockEdge.Right => _position with { X = _position.X + depth },
            DockEdge.Top => _position with { Y = _position.Y - depth },
            DockEdge.Bottom => _position with { Y = _position.Y + depth },
            _ => _position
        };
        Rectangle whole = new(translated, new Size(_diameter, _diameter));
        Rectangle visible = Rectangle.Intersect(whole, _workArea);
        if (visible.IsEmpty)
            return;
        _visibleScreen = visible;
        _shaping = true;
        try
        {
            Bounds = visible;
            // A borderless window can still have a minimum width. Extra pixels stay transparent.
            int x = Math.Min(Left, Math.Max(_workArea.Left, _workArea.Right - Width));
            int y = Math.Min(Top, Math.Max(_workArea.Top, _workArea.Bottom - Height));
            if (Left != x || Top != y) Location = new Point(x, y);
            _drawOffset = new Point(whole.X - Left, whole.Y - Top);
        }
        finally { _shaping = false; }
        if (_useRegion) SetFallbackRegion();
        PresentFrame();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        PresentFrame();
    }

    private void PresentFrame()
    {
        if (!IsHandleCreated || _shaping || _diameter <= 0 || _visibleScreen.IsEmpty || Width < 1 || Height < 1) return;
        if (_useRegion) { Invalidate(); return; }
        var size = new Size(Math.Max(Width, _diameter), Math.Max(Height, _diameter));
        if (_surface?.Pixels.Size != size)
        {
            _surface?.Dispose();
            _surface = new LayeredSurface(size);
        }
        using (var g = Graphics.FromImage(_surface.Pixels))
        {
            g.Clear(Color.Transparent);
            g.SetClip(new Rectangle(_visibleScreen.X - Left, _visibleScreen.Y - Top, _visibleScreen.Width, _visibleScreen.Height));
            DrawOrb(g);
        }
        if (!_surface.Present(Handle, Location, Size, (byte)Math.Round(_settings.FloatingOpacity * 255 / 100d)))
        {
            // A display driver that declines per-pixel composition can still show a clickable orb.
            _useRegion = true;
            BackColor = Theme.Rail;
            SetFallbackRegion();
            RecreateHandle();
            Opacity = _settings.FloatingOpacity / 100d;
            Invalidate();
        }
    }

    private void SetFallbackRegion()
    {
        using var outline = new GraphicsPath();
        outline.AddEllipse(new Rectangle(_drawOffset, new Size(_diameter, _diameter)));
        var region = new Region(outline);
        region.Intersect(new Rectangle(_visibleScreen.X - Left, _visibleScreen.Y - Top, _visibleScreen.Width, _visibleScreen.Height));
        Region = region;
    }

    // Also renders the orb when Windows requests a print or thumbnail.
    protected override void OnPaint(PaintEventArgs e) { if (_diameter > 0) DrawOrb(e.Graphics); }

    private void DrawOrb(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        var orb = new RectangleF(_drawOffset.X + .5f, _drawOffset.Y + .5f, _diameter - 1, _diameter - 1);
        using var body = new LinearGradientBrush(orb, Color.FromArgb(40, 88, 79), Theme.Rail, 62);
        g.FillEllipse(body, orb);
        float width = Math.Max(2.4f, _diameter * .061f);
        var ring = new RectangleF(orb.X + width, orb.Y + width, orb.Width - width * 2, orb.Height - width * 2);
        using var track = new Pen(Color.FromArgb(71, 111, 102), width * .72f);
        g.DrawEllipse(track, ring);

        double flash = _flashAt == 0 ? 0 : Math.Clamp(1 - (Environment.TickCount64 - _flashAt) / 760d, 0, 1);
        double progress = Math.Max(_progress.GetValueOrDefault(), flash);
        if (progress > 0)
        {
            using var fill = new Pen(Theme.Mint, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(fill, ring, -90, Math.Min(360, (float)(360 * progress)));
        }

        if (_revealed < .35 && !_dragging)
            return;

        float disk = _diameter * .64f;
        var round = new RectangleF(orb.Left + (_diameter - disk) / 2, orb.Top + (_diameter - disk) / 2, disk, disk);
        if (flash > .30)
        {
            DrawCheck(g, round, Theme.Mint, Math.Min(1, 5 * (1 - flash)));
        }
        else if (_icon is not null)
        {
            float pad = disk * .085f;
            g.DrawImage(_icon, RectangleF.Inflate(round, -pad, -pad));
        }
        else
        {
            DrawSave(g, round);
        }
    }

    internal static void DrawCheck(Graphics g, RectangleF area, Color color, double progress)
    {
        var a = new PointF(area.Left + area.Width * .27f, area.Top + area.Height * .52f);
        var b = new PointF(area.Left + area.Width * .44f, area.Top + area.Height * .69f);
        var c = new PointF(area.Left + area.Width * .74f, area.Top + area.Height * .36f);
        using var pen = new Pen(color, Math.Max(2.1f, area.Width * .08f))
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
        };
        if (progress < .38)
        {
            float t = (float)(progress / .38);
            g.DrawLine(pen, a, new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
        }
        else
        {
            float t = (float)((progress - .38) / .62);
            g.DrawLines(pen, [a, b, new PointF(b.X + (c.X - b.X) * t, b.Y + (c.Y - b.Y) * t)]);
        }
    }

    private static void DrawSave(Graphics g, RectangleF area)
    {
        float s = area.Width * .57f;
        var icon = new RectangleF(area.X + (area.Width - s) / 2, area.Y + (area.Height - s) / 2, s, s);
        using var pen = new Pen(Color.FromArgb(188, 246, 222), area.Width * .061f) { LineJoin = LineJoin.Round };
        g.DrawPolygon(pen, [new PointF(icon.Left, icon.Top), new PointF(icon.Right - s * .23f, icon.Top),
            new PointF(icon.Right, icon.Top + s * .23f), new PointF(icon.Right, icon.Bottom),
            new PointF(icon.Left, icon.Bottom)]);
        g.DrawRectangle(pen, icon.Left + s * .23f, icon.Top, s * .42f, s * .34f);
        g.DrawRectangle(pen, icon.Left + s * .20f, icon.Top + s * .60f, s * .60f, s * .40f);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _hint.Dispose();
            _surface?.Dispose();
            ContextMenuStrip?.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class StatusPopup : PassiveWindow
{
    private enum Mode { Countdown, Sent, Attention, Information }

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private readonly Font _titleFont = new("Microsoft YaHei UI", 11, FontStyle.Bold);
    private readonly Font _numberFont = new("Segoe UI", 15, FontStyle.Bold);
    private string _title = "";
    private string _detail = "";
    private Mode _mode;
    private int _seconds;
    private double _remaining;
    private long _startAt;
    private long _hideAt;
    private Rectangle? _anchor;
    private Action? _action;

    internal StatusPopup()
    {
        AutoScaleMode = AutoScaleMode.None;
        TopMost = true;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        _timer.Tick += (_, _) => Animate();
    }

    internal void Countdown(string name, int seconds, double remaining, Rectangle? anchor)
    {
        bool newState = !Visible || _mode != Mode.Countdown || _detail != name;
        _seconds = seconds;
        _remaining = remaining;
        if (newState)
            Present(Mode.Countdown, "自动保存倒计时", name, anchor, null, 0);
        else
        {
            if (_anchor != anchor)
            {
                _anchor = anchor;
                Place(0);
            }
            Invalidate();
        }
    }

    internal void CancelCountdown()
    {
        if (_mode == Mode.Countdown)
            Dismiss();
    }

    internal void HideResult()
    {
        if (_mode != Mode.Countdown)
            Dismiss();
    }

    internal void Sent(string name, Rectangle? anchor) =>
        Present(Mode.Sent, "已发送 Ctrl+S", name, anchor, null, 3000);

    internal void Attention(string title, string detail, Rectangle? anchor, Action? action = null) =>
        Present(Mode.Attention, title, detail, anchor, action, action is null ? 6100 : 13000);

    internal void Display(string detail, Rectangle? anchor) =>
        Present(Mode.Information, "保存助手", detail, anchor, null, 4200);

    private void Present(Mode mode, string title, string detail, Rectangle? anchor, Action? action, int duration)
    {
        _mode = mode;
        _title = title;
        _detail = detail;
        AccessibleName = $"{title} · {detail}";
        Cursor = action is null ? Cursors.Default : Cursors.Hand;
        _action = action;
        _anchor = anchor;
        _startAt = Environment.TickCount64;
        _hideAt = duration == 0 ? 0 : _startAt + duration;
        Place(Theme.Motion ? 8 : 0);
        Show();
        Invalidate();
        _timer.Start();
    }

    private void Place(int offset)
    {
        Rectangle area = _anchor is { } location
            ? Screen.FromRectangle(location).WorkingArea
            : Screen.FromPoint(Cursor.Position).WorkingArea;
        int w = Theme.Px(326, DeviceDpi);
        int h = Theme.Px(_action is null ? 82 : 103, DeviceDpi);
        int gap = Theme.Px(13, DeviceDpi);
        int x = area.Right - w - gap;
        int y = area.Bottom - h - gap;
        if (_anchor is { } orb)
        {
            y = orb.Top + (orb.Height - h) / 2;
            if (orb.Right + gap + w <= area.Right && orb.Left + orb.Width / 2 <= area.Left + area.Width / 2)
                x = orb.Right + gap;
            else if (orb.Left - gap - w >= area.Left)
                x = orb.Left - gap - w;
            else
                y = orb.Top - h - gap >= area.Top ? orb.Top - h - gap : orb.Bottom + gap;
        }
        Bounds = new Rectangle(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - w)),
            Math.Clamp(y + Theme.Px(offset, DeviceDpi), area.Top, Math.Max(area.Top, area.Bottom - h)), w, h);
    }

    private void Animate()
    {
        long now = Environment.TickCount64;
        if (_hideAt != 0 && now >= _hideAt)
        {
            Dismiss();
            return;
        }
        double entered = Theme.Motion ? Theme.Ease((now - _startAt) / 205d) : 1;
        double fade = _hideAt == 0 || !Theme.Motion ? 1 : Math.Clamp((_hideAt - now) / 175d, .13, 1);
        Opacity = (.84 + entered * .16) * fade;
        if (now - _startAt < 235)
            Place((int)Math.Round(8 * (1 - entered)));
        if (_mode == Mode.Sent && now - _startAt < 300)
            Invalidate();
        if (_hideAt == 0 && now - _startAt >= 300)
            _timer.Stop();
    }

    private void Dismiss()
    {
        _timer.Stop();
        _action = null;
        Hide();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (ClientSize.Width > 0 && ClientSize.Height > 0)
        {
            using var rounded = Theme.Round(ClientRectangle, Theme.Px(16, DeviceDpi));
            Region = new Region(rounded);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _action is { } action)
        {
            Dismiss();
            action();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(251, 254, 253));
        using var border = new Pen(Theme.Line);
        using var path = Theme.Round(Rectangle.Inflate(ClientRectangle, -1, -1), Theme.Px(15, DeviceDpi));
        g.DrawPath(border, path);

        int u(int value) => Theme.Px(value, DeviceDpi);
        int x = u(66);
        Color color = _mode == Mode.Attention ? Color.FromArgb(148, 83, 15) : Theme.Accent;
        var icon = new Rectangle(u(14), u(17), u(41), u(41));
        using var circle = new SolidBrush(_mode == Mode.Attention ? Color.FromArgb(255, 241, 211) : Theme.Selected);
        g.FillEllipse(circle, icon);
        if (_mode == Mode.Countdown)
        {
            using var pen = new Pen(Theme.Accent, u(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            if (_remaining > 0)
                g.DrawArc(pen, Rectangle.Inflate(icon, -1, -1), -90, (float)(360 * _remaining));
            TextRenderer.DrawText(g, _seconds.ToString(), _numberFont, icon, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        else if (_mode == Mode.Sent)
        {
            double time = Theme.Motion ? Theme.Ease((Environment.TickCount64 - _startAt) / 275d) : 1;
            SaveOrb.DrawCheck(g, icon, color, time);
        }
        else
        {
            TextRenderer.DrawText(g, _mode == Mode.Attention ? "!" : "i", _numberFont, icon, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        int textWidth = Math.Max(1, Width - x - u(13));
        TextRenderer.DrawText(g, _title, _titleFont, new Rectangle(x, u(13), textWidth, u(25)), Theme.Ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, _detail, Font, new Rectangle(x, u(40), textWidth, u(_action is null ? 30 : 33)), Theme.Muted,
            TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (_action is not null)
            TextRenderer.DrawText(g, "点击返回软件", Font, new Rectangle(x, u(75), textWidth, u(20)), color);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _titleFont.Dispose();
            _numberFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
