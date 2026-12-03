using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace CtrlSSaveAssistant;

internal sealed record CatalogItem(string Key, string Name, string Category, CatalogProduct? Product,
    IndustryApp[] Paths, IndustryApp? Selected)
{
    internal bool Available => Selected?.OnDisk == true;
}

internal sealed class CatalogArtwork : IDisposable
{
    private readonly Dictionary<(string, bool), Bitmap> _marks = new();

    internal Bitmap For(CatalogItem item, AppIconCache local)
    {
        if (item.Selected is { OnDisk: true } app && local.Find(app.ExePath) is { } icon)
            return icon;
        var key = (item.Key, item.Available);
        if (_marks.TryGetValue(key, out var cached))
            return cached;
        using var stream = item.Product is { } product
            ? typeof(CatalogArtwork).Assembly.GetManifestResourceStream($"catalog.{product.Id}.png") : null;
        using var source = stream is not null ? new Bitmap(stream)
            : SettingsStore.ReadCustomIcon(item.Selected?.ExePath) ?? SystemIcons.Application.ToBitmap();
        var result = new Bitmap(source.Width, source.Height);
        using var graphics = Graphics.FromImage(result);
        using var colors = new ImageAttributes();
        if (!item.Available)
        {
            colors.SetColorMatrix(new ColorMatrix(new float[][] {
                [.22f,.22f,.22f,0,0], [.52f,.52f,.52f,0,0], [.08f,.08f,.08f,0,0],
                [0,0,0,.86f,0], [.12f,.12f,.12f,0,1] }));
        }
        graphics.DrawImage(source, new Rectangle(0, 0, result.Width, result.Height),
            0, 0, source.Width, source.Height, GraphicsUnit.Pixel, colors);
        _marks.Add(key, result);
        return result;
    }

    public void Dispose()
    {
        foreach (var mark in _marks.Values)
            mark.Dispose();
    }
}

internal sealed class CategoryHeader : Button
{
    private static readonly Font HeadingFont = new("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
    private readonly string _count;
    internal bool Expanded { get; }

    internal CategoryHeader(string name, int installed, int total, bool expanded)
    {
        Text = name;
        _count = $"已安装 {installed} / {total}";
        Expanded = expanded;
        AccessibleName = $"{name}，{_count}，展开或折叠";
        Cursor = Cursors.Hand;
        FlatStyle = FlatStyle.Flat;
        DoubleBuffered = true;
        Font = HeadingFont;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Theme.Canvas);
        int u(int x) => Theme.Px(x, DeviceDpi);
        var area = Rectangle.Inflate(ClientRectangle, -1, -1);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var panel = Theme.Round(area, u(8));
        using var fill = new SolidBrush(Expanded ? Theme.Selected : Theme.Surface);
        using var border = new Pen(Theme.Line);
        g.FillPath(fill, panel);
        g.DrawPath(border, panel);
        float x = u(15), y = Height / 2f, d = u(4);
        using var pen = new Pen(Theme.Accent, u(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        PointF[] chevron = Expanded ? [new(x, y - d / 2), new(x + d, y + d / 2), new(x + 2 * d, y - d / 2)]
            : [new(x + d / 2, y - d), new(x + 1.5f * d, y), new(x + d / 2, y + d)];
        g.DrawLines(pen, chevron);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
        TextRenderer.DrawText(g, Text, Font, new Rectangle(u(35), 0, Width - u(180), Height), Theme.Ink, flags);
        TextRenderer.DrawText(g, _count, Parent?.Font ?? Font, new Rectangle(Width - u(142), 0, u(126), Height),
            Theme.Muted, flags | TextFormatFlags.Right);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(area, -u(4), -u(4)));
    }
}

internal enum RuleKind { AutoSave, GuardClose, GuardShutdown }

internal sealed class ProductCard : Panel
{
    private static readonly Font TitleFont = new("Microsoft YaHei UI", 9.75f, FontStyle.Bold);
    private static readonly Font ActionFont = new("Microsoft YaHei UI", 8.5f);
    internal CatalogItem Item { get; }
    internal bool Folded { get; private set; }
    private readonly Button _logo;
    private readonly Button _fold;
    private readonly Button _open;
    private readonly Button _status;
    private readonly Label _title;
    private readonly SlidingSwitch[] _switches;

    internal ProductCard(CatalogItem item, Bitmap mark, Func<RuleKind, CheckState> state, bool folded, ToolTip tips,
        Action bind, Action launch, Action<Control> chooseCopy, Action<bool> fold, Action<RuleKind, bool> setRule)
    {
        Item = item;
        Folded = folded;
        BackColor = Theme.Canvas;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        AccessibleName = item.Name;
        _logo = ActionButton($"{item.Name} 选择主程序");
        _logo.BackgroundImage = mark;
        _logo.BackgroundImageLayout = ImageLayout.Zoom;
        _logo.Click += (_, _) => bind();
        tips.SetToolTip(_logo, $"点击选择 {item.Name} 的主程序");
        _title = new Label
        {
            Text = item.Name,
            AutoEllipsis = true,
            AutoSize = false,
            BackColor = Theme.Surface,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = TitleFont,
            ForeColor = item.Available ? Theme.Ink : Theme.Muted
        };
        tips.SetToolTip(_title, item.Name);
        _fold = ActionButton($"{item.Name} 展开或折叠规则");
        _fold.Click += (_, _) =>
        {
            Folded = !Folded;
            UpdateFold();
            fold(Folded);
        };
        _status = ActionButton($"{item.Name} 安装路径");
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Cursor = item.Paths.Length > 1 ? Cursors.Hand : Cursors.Default;
        _status.TabStop = item.Paths.Length > 1;
        _status.Click += (_, _) => { if (item.Paths.Length > 1) chooseCopy(_status); };
        tips.SetToolTip(_status, item.Paths.Length > 1 ? $"点击选择「打开」使用的路径，三个开关适用于此软件全部路径。\n{item.Selected?.ExePath}" :
            item.Selected?.ExePath ?? "点击 Logo 选择已安装的主程序");
        _open = ActionButton($"打开 {item.Name}");
        _open.Text = "打开";
        _open.ForeColor = Theme.Accent;
        _open.Enabled = item.Available;
        _open.Visible = item.Available;
        _open.Click += (_, _) => launch();
        _switches = [
            MakeSwitch("自动保存", RuleKind.AutoSave, "在这个窗口持续聚焦时定时发送 Ctrl+S"),
            MakeSwitch("强制关闭拦截", RuleKind.GuardClose, "经助手提交的关闭请求需要确认"),
            MakeSwitch("关机拦截", RuleKind.GuardShutdown, "Windows 关机或重启时尝试暂缓") ];
        Controls.AddRange([_logo, _title, _fold, _status, _open, .. _switches]);
        UpdateFold();
        RefreshStatus([]);

        SlidingSwitch MakeSwitch(string label, RuleKind kind, string tip)
        {
            var value = state(kind);
            var toggle = new SlidingSwitch(label, value == CheckState.Checked)
            {
                AccessibleName = $"{item.Name} {label}",
                BackColor = Theme.Surface,
                ForeColor = Theme.Ink,
                Enabled = item.Available
            };
            if (value == CheckState.Indeterminate)
            {
                toggle.ShowPartial();
                tip += "。部分路径已开启，点击对全部路径开启。";
            }
            toggle.CheckedChanged += (_, _) => setRule(kind, toggle.Checked);
            tips.SetToolTip(toggle, tip);
            return toggle;
        }
    }

    private static Button ActionButton(string accessibleName)
    {
        var button = new Button
        {
            AccessibleName = accessibleName,
            FlatStyle = FlatStyle.Flat,
            UseVisualStyleBackColor = false,
            BackColor = Theme.Surface,
            ForeColor = Theme.Muted,
            Cursor = Cursors.Hand,
            Font = ActionFont,
            Padding = Padding.Empty,
            Margin = Padding.Empty
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Theme.Selected;
        return button;
    }

    private void UpdateFold()
    {
        _fold.Text = Folded ? "▸" : "▾";
        foreach (var toggle in _switches)
            toggle.Visible = !Folded;
    }

    internal void RefreshStatus(IEnumerable<int> running)
    {
        int count = running.Count();
        string text = count > 1 ? $"运行中 ×{count}" : count == 1 ? "运行中" : Item.Available ? "已安装" : "未检测到";
        if (Item.Paths.Length > 1)
            text += $" · {Item.Paths.Length} 路径 ▾";
        if (_status.Text != text)
            _status.Text = text;
        _status.ForeColor = count > 0 ? Theme.Accent : Theme.Muted;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_switches is null) return;
        int u(int x) => Theme.Px(x, DeviceDpi);
        _logo.SetBounds(u(12), u(13), u(40), u(40));
        _title.SetBounds(u(61), u(7), Math.Max(1, Width - u(90)), u(27));
        _fold.SetBounds(Width - u(30), u(6), u(23), u(25));
        _status.SetBounds(u(59), u(34), Math.Max(1, Width - u(110)), u(24));
        _open.SetBounds(Width - u(47), u(34), u(39), u(24));
        for (int i = 0; i < _switches.Length; i++)
            _switches[i].SetBounds(u(14), u(66 + i * 29), Math.Max(1, Width - u(24)), u(29));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = Theme.Round(Rectangle.Inflate(ClientRectangle, -1, -1), Theme.Px(10, DeviceDpi));
        using var surface = new SolidBrush(Theme.Surface);
        using var line = new Pen(Theme.Line);
        g.FillPath(surface, shape);
        g.DrawPath(line, shape);
        if (!Folded)
            g.DrawLine(line, Theme.Px(13, DeviceDpi), Theme.Px(62, DeviceDpi),
                Width - Theme.Px(13, DeviceDpi), Theme.Px(62, DeviceDpi));
    }
}
