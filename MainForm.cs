namespace CtrlSSaveAssistant;

internal sealed partial class MainForm : Form
{
    private const int StatusColumn = 2;
    private const int AutoSaveColumn = 3;
    private const int GuardCloseColumn = 4;
    private const int GuardShutdownColumn = 5;
    private const int PathColumn = 6;

    private readonly Panel _pageHost = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly RulesGrid _processGrid = new();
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
    private bool _rendering;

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
        AddNote(schedule, "前台软件到期时发送 Ctrl+S。\n后台软件到期后，切回时再提示保存。\n倒计时设为 0 可关闭。");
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

    private Control BuildProcessPage()
    {
        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
            Padding = new Padding(27, 22, 27, 13), Margin = Padding.Empty
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        page.Controls.Add(Heading("行业软件", 22), 0, 0);

        var searchLine = new TableLayoutPanel
        {
            ColumnCount = 3, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty
        };
        searchLine.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchLine.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 136));
        searchLine.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
        _processSearch.PlaceholderText = "搜索软件、类别、PID 或路径";
        _processSearch.AccessibleName = "搜索行业软件";
        _processSearch.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _processSearch.Margin = new Padding(0, 0, 12, 0);
        _processSearch.TextChanged += (_, _) => RenderAppGrid();
        searchLine.Controls.Add(_processSearch, 0, 0);
        var addButton = MakeButton("添加主程序", 108);
        addButton.Dock = DockStyle.Fill;
        addButton.Margin = new Padding(0, 5, 7, 5);
        addButton.Click += (_, _) => AddExecutableRule();
        searchLine.Controls.Add(addButton, 1, 0);
        _scanButton = MakeButton("重新扫描", 108, primary: true);
        _scanButton.Dock = DockStyle.Fill;
        _scanButton.Margin = new Padding(0, 5, 0, 5);
        _scanButton.Click += (_, _) => RefreshProcessList();
        searchLine.Controls.Add(_scanButton, 2, 0);
        page.Controls.Add(searchLine, 0, 1);

        var hint = new Label
        {
            Text = "同一主程序的多个实例共用规则。强制关闭拦截适用于经助手提交的关闭请求。",
            ForeColor = Theme.Muted, Dock = DockStyle.Fill, Margin = Padding.Empty,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
        };
        page.Controls.Add(hint, 0, 2);
        ConfigureGrid();
        page.Controls.Add(_processGrid, 0, 3);
        _processSummary.Text = "等待扫描本机行业软件";
        _processSummary.Dock = DockStyle.Fill;
        _processSummary.Margin = Padding.Empty;
        _processSummary.ForeColor = Theme.Muted;
        _processSummary.TextAlign = ContentAlignment.MiddleLeft;
        page.Controls.Add(_processSummary, 0, 4);
        return page;
    }

    private void ConfigureGrid()
    {
        _processGrid.Dock = DockStyle.Fill;
        _processGrid.Margin = Padding.Empty;
        _processGrid.BackgroundColor = Theme.Surface;
        _processGrid.GridColor = Theme.Line;
        _processGrid.BorderStyle = BorderStyle.None;
        _processGrid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        _processGrid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        _processGrid.ColumnHeadersHeight = 37;
        _processGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _processGrid.EnableHeadersVisualStyles = false;
        _processGrid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Selected;
        _processGrid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Ink;
        _processGrid.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9, FontStyle.Bold);
        _processGrid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _processGrid.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 0, 3, 0);
        _processGrid.DefaultCellStyle.ForeColor = Theme.Ink;
        _processGrid.DefaultCellStyle.Padding = new Padding(7, 0, 5, 0);
        _processGrid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(232, 246, 241);
        _processGrid.DefaultCellStyle.SelectionForeColor = Theme.Ink;
        _processGrid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(247, 251, 250);
        _processGrid.RowTemplate.Height = 35;
        _processGrid.RowHeadersVisible = false;
        _processGrid.MultiSelect = false;
        _processGrid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _processGrid.AllowUserToAddRows = false;
        _processGrid.AllowUserToDeleteRows = false;
        _processGrid.AllowUserToResizeRows = false;
        _processGrid.AutoGenerateColumns = false;
        _processGrid.AccessibleName = "本机行业软件与保存规则";

        _processGrid.Columns.Add(TextColumn("软件", 186));
        _processGrid.Columns.Add(TextColumn("类别", 120));
        _processGrid.Columns.Add(TextColumn("状态", 107));
        _processGrid.Columns.Add(RuleColumn("自动保存", "后台到期后等待切回，保存时向当前工作窗口发送 Ctrl+S。", 105));
        _processGrid.Columns.Add(RuleColumn("强制关闭拦截", "经助手提交的关闭请求需人工确认。", 147));
        _processGrid.Columns.Add(RuleColumn("关机拦截", "收到 Windows 关机或重启通知时尝试暂缓。", 106));
        var path = TextColumn("主程序路径", 165);
        path.MinimumWidth = 120;
        path.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        _processGrid.Columns.Add(path);
        _processGrid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_processGrid.IsCurrentCellDirty && _processGrid.CurrentCell is SwitchCell)
                _processGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _processGrid.CellValueChanged += ProcessRuleChanged;
    }

    private async void RefreshProcessList()
    {
        if (_scan is not null)
            return;
        using var scan = new CancellationTokenSource();
        _scan = scan;
        _scanButton.Enabled = false;
        _processSummary.Text = "正在查找已安装和运行中的行业软件…";
        var configured = ManagedRules.Select(rule => new AppReference(rule.ExePath, rule.Name)).ToArray();
        try
        {
            _apps = await Task.Run(() => IndustryCatalog.Scan(configured, scan.Token), scan.Token);
            if (IsDisposed || scan.IsCancellationRequested)
                return;
            _scanned = true;
            MergeConfiguredApps();
            RefreshRunningApps();
            RenderAppGrid();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
            // Closing the assistant cancels the scan.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
            System.ComponentModel.Win32Exception)
        {
            if (!IsDisposed)
                _processSummary.Text = "扫描未完成。可以重新扫描或手动添加主程序。";
        }
        finally
        {
            _scan = null;
            if (!IsDisposed)
                _scanButton.Enabled = true;
        }
    }

    private void MergeConfiguredApps()
    {
        var items = _apps.ToDictionary(app => app.ExePath, StringComparer.OrdinalIgnoreCase);
        foreach (var rule in ManagedRules)
        {
            if (!items.ContainsKey(rule.ExePath))
                items.Add(rule.ExePath, new IndustryApp(DisplayName(rule), "已添加", rule.ExePath, File.Exists(rule.ExePath)));
        }
        _apps = items.Values.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(app => app.ExePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private void AddExecutableRule()
    {
        using var chooser = new OpenFileDialog
        {
            Title = "选择本机行业软件的主程序", Filter = "Windows 程序 (*.exe)|*.exe", CheckFileExists = true
        };
        if (chooser.ShowDialog(this) != DialogResult.OK)
            return;
        string path = chooser.FileName;
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || IndustryCatalog.IsSystemProgram(path) ||
            string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
        {
            UpdateStatus("请选择本机行业软件的主程序。");
            return;
        }
        if (RuleFor(path) is null)
        {
            _settings.Rules.Add(new AppRule { ExePath = path, Name = IndustryCatalog.ProductName(path)
                ?? Path.GetFileNameWithoutExtension(path) });
            CommitSettings();
        }
        MergeConfiguredApps();
        RefreshRunningApps();
        _processSearch.Text = path;
        RenderAppGrid();
    }

    private IEnumerable<string> ListedPaths() =>
        _appsPageShown && Visible ? _apps.Select(app => app.ExePath) : [];

    private void SetRunningApps(IReadOnlyList<ProcessEntry> processes, long now)
    {
        if (!_appsPageShown)
            return;
        _running = processes.Where(process => process.ExePath is not null)
            .ToLookup(process => process.ExePath!, process => process.Pid, StringComparer.OrdinalIgnoreCase);
        foreach (DataGridViewRow row in _processGrid.Rows)
            if (row.Tag is IndustryApp app)
                SetStatusCell(row, app, now);
        UpdateAppSummary();
    }

    private void RenderAppGrid()
    {
        string search = _processSearch.Text.Trim();
        long now = Environment.TickCount64;
        _processGrid.SuspendLayout();
        _rendering = true;
        _processGrid.ResetMotions();
        try
        {
            _processGrid.Rows.Clear();
            foreach (var app in _apps.Where(app => Matches(app, search)))
            {
                var rule = RuleFor(app.ExePath);
                int index = _processGrid.Rows.Add(app.Name, app.Category, "", rule?.AutoSave ?? false,
                    rule?.GuardClose ?? false, rule?.GuardShutdown ?? false, app.ExePath);
                var row = _processGrid.Rows[index];
                row.Tag = app;
                row.Cells[0].ToolTipText = app.Name;
                row.Cells[1].ToolTipText = app.Category;
                row.Cells[PathColumn].ToolTipText = app.ExePath;
                SetStatusCell(row, app, now);
            }
            _processGrid.ClearSelection();
        }
        finally
        {
            _rendering = false;
            _processGrid.ResumeLayout();
        }
        UpdateAppSummary();
    }

    private bool Matches(IndustryApp app, string search) => search.Length == 0 ||
        app.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
        app.Category.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
        app.ExePath.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        _running[app.ExePath].Any(pid => pid.ToString().Contains(search, StringComparison.Ordinal));

    private void SetStatusCell(DataGridViewRow row, IndustryApp app, long now)
    {
        var pids = _running[app.ExePath];
        int count = pids.Count();
        var cell = row.Cells[StatusColumn];
        string status = count == 0 ? (app.OnDisk ? "已安装" : "路径待检查") :
            _cadence.IsDue(app.ExePath, now) ? "待保存" :
            count == 1 ? "运行中" : $"运行 ×{count}";
        if (!Equals(cell.Value, status))
            cell.Value = status;
        cell.ToolTipText = count == 0 ? "" : $"PID {string.Join("、", pids)}";
    }

    private void UpdateAppSummary()
    {
        if (_scan is not null && !_scanned || !_scanned && _apps.Count == 0)
            return;
        int runningCount = _apps.Count(app => _running.Contains(app.ExePath));
        _processSummary.Text = _apps.Count == 0
            ? "未找到可识别的行业软件。可用「添加主程序」补充。"
            : $"共 {_apps.Count} 个主程序 · {runningCount} 个运行中 · 当前显示 {_processGrid.RowCount} 项";
    }

    private void ProcessRuleChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (_rendering || e.RowIndex < 0 || e.ColumnIndex is < AutoSaveColumn or > GuardShutdownColumn ||
            _processGrid.Rows[e.RowIndex] is not { Tag: IndustryApp app } row ||
            row.Cells[e.ColumnIndex].Value is not bool value)
            return;
        var rule = RuleFor(app.ExePath);
        if (rule is null)
        {
            rule = new AppRule { ExePath = app.ExePath, Name = app.Name };
            _settings.Rules.Add(rule);
        }
        switch (e.ColumnIndex)
        {
            case AutoSaveColumn: rule.AutoSave = value; break;
            case GuardCloseColumn: rule.GuardClose = value; break;
            case GuardShutdownColumn: rule.GuardShutdown = value; break;
        }
        _processGrid.Animate(e.ColumnIndex, e.RowIndex);
        CommitSettings();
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

    private static DataGridViewTextBoxColumn TextColumn(string title, int width) => new()
    {
        HeaderText = title, Width = width, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable
    };

    private static DataGridViewColumn RuleColumn(string title, string help, int width)
    {
        var column = new DataGridViewColumn(new SwitchCell())
        {
            HeaderText = title, ToolTipText = help, Width = width,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = new DataGridViewCellStyle { NullValue = false }
        };
        column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        return column;
    }

    private void CommitSettings()
    {
        SaveSettings();
        ApplySettings();
    }

    private void UpdateStatus(string message) => _activityStatus.Text = message;
    internal void SetRiskStatus(string message) => _riskStatus.Text = message;
}
