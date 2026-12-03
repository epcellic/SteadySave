namespace CtrlSSaveAssistant;

internal sealed partial class MainForm : Form
{
    private readonly Panel _pageHost = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly TextBox _processSearch = new();
    private readonly Label _processSummary = new();
    private readonly Label _activityStatus = new();
    private readonly Label _riskStatus = new();
    private Control _homePage = null!;
    private Control _processPage = null!;
    private NavigationRail _navigation = null!;
    private Button _scanButton = null!;
    private IReadOnlyList<IndustryApp> _apps = [];
    private ILookup<string, int> _running = Array.Empty<(string Path, int Pid)>()
        .ToLookup(item => item.Path, item => item.Pid, StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _scan;
    private bool _appsPageShown;
    private bool _scanned;


    public MainForm(AppSettings settings)
    {
        _settings = settings;
        Text = "Ctrl+S 保存助手";
        Font = new Font("Microsoft YaHei UI", 10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1080, 670);
        MinimumSize = new Size(900, 600);
        BackColor = Theme.Canvas;
        ForeColor = Theme.Ink;

        SuspendLayout();
        var shell = new Panel { Dock = DockStyle.Fill };
        var content = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        content.Controls.Add(_pageHost, 0, 0);
        _activityStatus.Text = "就绪";
        _activityStatus.Dock = DockStyle.Fill;
        _activityStatus.Margin = Padding.Empty;
        _activityStatus.BackColor = Theme.Surface;
        _activityStatus.ForeColor = Theme.Muted;
        _activityStatus.Padding = new Padding(26, 0, 10, 0);
        _activityStatus.TextAlign = ContentAlignment.MiddleLeft;
        _activityStatus.AutoEllipsis = true;
        content.Controls.Add(_activityStatus, 0, 1);

        _navigation = new NavigationRail(SwitchPage) { Location = Point.Empty, TabIndex = 0 };
        shell.Controls.Add(content);
        shell.Controls.Add(_navigation);
        _navigation.BringToFront();

        void Arrange()
        {
            int left = _navigation.CollapsedWidth;
            content.SetBounds(left, 0, Math.Max(0, shell.ClientSize.Width - left), shell.ClientSize.Height);
            _navigation.Height = shell.ClientSize.Height;
        }
        shell.Resize += (_, _) => Arrange();
        _navigation.DpiChangedAfterParent += (_, _) => Arrange();
        Controls.Add(shell);
        Arrange();

        _homePage = BuildHomePage();
        _processPage = BuildProcessPage();
        _pageHost.Controls.Add(_processPage);
        _pageHost.Controls.Add(_homePage);
        SwitchPage(showProcesses: false);
        ResumeLayout(performLayout: true);
        InitializeRuntime();
    }

    private void SwitchPage(bool showProcesses)
    {
        _appsPageShown = showProcesses;
        _pageHost.SuspendLayout();
        _homePage.Visible = !showProcesses;
        _processPage.Visible = showProcesses;
        (showProcesses ? _processPage : _homePage).BringToFront();
        _pageHost.ResumeLayout();
        _navigation.SetPage(showProcesses);
        if (showProcesses && !_scanned && _scan is null)
            RefreshProcessList();
        else if (showProcesses)
            RefreshRunningApps();
    }

    private Control BuildHomePage()
    {
        var page = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(27, 22, 27, 16) };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2, RowCount = 2, Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = Heading("主页", 22);
        title.Margin = new Padding(0, 0, 0, 19);
        layout.Controls.Add(title, 0, 0);
        layout.SetColumnSpan(title, 2);

        var schedule = Card("定时保存");
        schedule.Margin = new Padding(0, 0, 8, 0);
        AddSwitch(schedule, "启用自动保存", _settings.Enabled, value => _settings.Enabled = value);
        AddScheduleEditors(schedule);
        AddNote(schedule, "仅向当前聚焦且已启用的窗口发送 Ctrl+S。\n切换窗口后重新计时。倒计时设为 0 可关闭。");
        var send = MakeButton("立即发送 Ctrl+S", 190, primary: true);
        send.Margin = new Padding(0, 8, 0, 0);
        send.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        send.Click += (_, _) => SaveActiveWindow();
        AddRow(schedule, send, 55);
        layout.Controls.Add(schedule, 0, 1);

        var appearance = Card("悬浮球与提醒");
        appearance.Margin = new Padding(8, 0, 0, 0);
        AddSwitch(appearance, "显示悬浮球", _settings.ShowFloating, value => _settings.ShowFloating = value);
        AddSwitch(appearance, "拖到屏幕边缘时自动收纳", _settings.DockAtEdge, value => _settings.DockAtEdge = value);
        AddNumeric(appearance, "悬浮球直径", "像素", 36, 240, _settings.FloatingWidth, value => _settings.FloatingWidth = value);
        AddNumeric(appearance, "悬浮球不透明度", "%", 50, 100, _settings.FloatingOpacity,
            value => _settings.FloatingOpacity = value);
        AddSwitch(appearance, "悬浮球始终置顶", _settings.FloatingTopmost, value => _settings.FloatingTopmost = value);
        AddSwitch(appearance, "显示发送结果与保存问题", _settings.ShowNotifications, value => _settings.ShowNotifications = value);
        AddSwitch(appearance, "监测外部强制关闭命令", _settings.WatchRisk, value => _settings.WatchRisk = value);
        _riskStatus.ForeColor = Theme.Muted;
        _riskStatus.Dock = DockStyle.Fill;
        _riskStatus.AutoEllipsis = true;
        _riskStatus.TextAlign = ContentAlignment.MiddleLeft;
        AddRow(appearance, _riskStatus, 38);
        layout.Controls.Add(appearance, 1, 1);
        page.Controls.Add(layout);
        return page;
    }

    private void AddSwitch(TableLayoutPanel card, string label, bool value, Action<bool> change)
    {
        var control = new SlidingSwitch(label, value) { Dock = DockStyle.Fill, BackColor = Theme.Surface };
        control.CheckedChanged += (_, _) =>
        {
            change(control.Checked);
            CommitSettings();
        };
        AddRow(card, control, 43);
    }

    private void AddNumeric(TableLayoutPanel card, string label, string unit, int min, int max, int value,
        Action<int> change)
    {
        var number = MakeNumberEditor(label, unit, min, max, value);
        AddQuantityRow(card, label, number, UnitLabel(unit));
        number.ValueChanged += (_, _) =>
        {
            change((int)number.Value);
            CommitSettings();
        };
    }

    private void AddScheduleEditors(TableLayoutPanel card)
    {
        const string intervalLabel = "保存间隔";
        const string countdownLabel = "提前倒计时";
        DurationUnit display = _settings.IntervalUnit;
        var amount = MakeNumberEditor(intervalLabel, "", SaveInterval.MinimumAmount(display),
            SaveInterval.MaximumAmount(display), _settings.IntervalSeconds / SaveInterval.SecondsPerUnit(display));
        var unit = new ComboBox
        {
            Name = "保存间隔单位", AccessibleName = "保存间隔单位", DropDownStyle = ComboBoxStyle.DropDownList,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 3, 0)
        };
        unit.Items.AddRange(["秒", "分钟", "小时"]);
        unit.SelectedIndex = (int)display;
        AddQuantityRow(card, intervalLabel, amount, unit);

        var countdown = MakeNumberEditor(countdownLabel, "秒", 0,
            SaveInterval.CountdownLimit(_settings.IntervalSeconds), _settings.CountdownSeconds);
        AddQuantityRow(card, countdownLabel, countdown, UnitLabel("秒"));

        bool updating = false;
        void ChangeInterval()
        {
            if (updating || unit.SelectedIndex < 0)
                return;
            updating = true;
            try
            {
                display = (DurationUnit)unit.SelectedIndex;
                int minimum = SaveInterval.MinimumAmount(display);
                int maximum = SaveInterval.MaximumAmount(display);
                int requested = Math.Clamp((int)amount.Value, minimum, maximum);
                amount.Minimum = minimum;
                amount.Maximum = maximum;
                amount.Value = requested;
                _settings.IntervalUnit = display;
                _settings.IntervalSeconds = requested * SaveInterval.SecondsPerUnit(display);

                int countdownLimit = SaveInterval.CountdownLimit(_settings.IntervalSeconds);
                _settings.CountdownSeconds = Math.Min(_settings.CountdownSeconds, countdownLimit);
                countdown.Maximum = countdownLimit;
                countdown.Value = _settings.CountdownSeconds;
            }
            finally
            {
                updating = false;
            }
            CommitSettings();
        }

        amount.ValueChanged += (_, _) => ChangeInterval();
        unit.SelectedIndexChanged += (_, _) => ChangeInterval();
        countdown.ValueChanged += (_, _) =>
        {
            if (updating)
                return;
            _settings.CountdownSeconds = (int)countdown.Value;
            CommitSettings();
        };
    }

    private static NumericUpDown MakeNumberEditor(string label, string unit, int min, int max, int value) => new()
    {
        AccessibleName = unit.Length == 0 ? label : $"{label}（{unit}）",
        Name = label, Minimum = min, Maximum = max,
        Value = Math.Clamp(value, min, max), TextAlign = HorizontalAlignment.Center,
        Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 7, 0)
    };

    private static Label UnitLabel(string unit) => new()
    {
        Text = unit, ForeColor = Theme.Muted, Anchor = AnchorStyles.Left, AutoSize = true,
        TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, 3, 0)
    };

    private static void AddQuantityRow(TableLayoutPanel card, string label, NumericUpDown number, Control unit)
    {
        var row = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 91));
        row.Controls.Add(new Label
        {
            Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty
        }, 0, 0);
        row.Controls.Add(number, 1, 0);
        row.Controls.Add(unit, 2, 0);
        AddRow(card, row, 43);
    }

    private static TableLayoutPanel Card(string title)
    {
        var card = new TableLayoutPanel
        {
            BackColor = Theme.Surface, Padding = new Padding(18, 15, 18, 14), ColumnCount = 1,
            GrowStyle = TableLayoutPanelGrowStyle.AddRows, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top
        };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddRow(card, Heading(title, 14), 40);
        return card;
    }

    private static void AddRow(TableLayoutPanel card, Control control, int height)
    {
        int row = card.RowCount++;
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        card.Controls.Add(control, 0, row);
    }

    private static void AddNote(TableLayoutPanel card, string text)
    {
        AddRow(card, new Label
        {
            Text = text, Dock = DockStyle.Fill, ForeColor = Theme.Muted,
            Margin = new Padding(0, 6, 0, 0), TextAlign = ContentAlignment.TopLeft
        }, 86);
    }

    private static Label Heading(string title, float size) => new()
    {
        Text = title, AutoSize = true, ForeColor = Theme.Ink,
        Font = new Font("Microsoft YaHei UI", size, FontStyle.Bold), Margin = Padding.Empty,
        TextAlign = ContentAlignment.MiddleLeft
    };

    private static Button MakeButton(string label, int width, bool primary = false)
    {
        var button = new Button
        {
            Text = label, AccessibleName = label, Width = width, Height = 36, FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand, ForeColor = primary ? Color.White : Theme.Accent,
            BackColor = primary ? Theme.Accent : Theme.Surface, UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = Theme.Line;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(23, 128, 104) : Theme.Selected;
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(15, 91, 76) : Theme.Selected;
        return button;
    }

    private void CommitSettings()
    {
        SaveSettings();
        ApplySettings();
    }

    private void UpdateStatus(string message) => _activityStatus.Text = message;
    internal void SetRiskStatus(string message) => _riskStatus.Text = message;
}
