using System.ComponentModel;
using System.Diagnostics;

namespace CtrlSSaveAssistant;

internal sealed partial class MainForm
{
    private readonly Panel _catalogScroll = new() { AutoScroll = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly CatalogPanel _sheet = new();
    private readonly ToolTip _cardTips = new();
    private readonly CatalogArtwork _artwork = new();
    private readonly List<CatalogSection> _sections = [];
    private readonly System.Windows.Forms.Timer _catalogFrames = new() { Interval = 15 };
    private int _catalogWidth;
    private bool _layingOutCatalog;
    private readonly HashSet<string> _foldedCards = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _foldedSearchGroups = new();
    private IReadOnlyList<IndustryApp> _detected = [];
    private List<CatalogItem> _items = [];

    private Control BuildProcessPage()
    {
        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(26, 18, 20, 7),
            Margin = Padding.Empty
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in new[] { 50, 42, 32 })
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        page.Controls.Add(Heading("行业软件", 22), 0, 0);
        var commands = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        commands.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        commands.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124));
        commands.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 102));
        Theme.SizeForDpi(commands, dpi =>
        {
            commands.ColumnStyles[1].Width = Theme.Px(107, dpi);
            commands.ColumnStyles[2].Width = Theme.Px(103, dpi);
            page.RowStyles[0].Height = Theme.Px(44, dpi);
            page.RowStyles[1].Height = Theme.Px(39, dpi);
            page.RowStyles[2].Height = Theme.Px(28, dpi);
        });
        _processSearch.PlaceholderText = "搜索软件、分类、PID 或路径";
        _processSearch.AccessibleName = "搜索行业软件";
        _processSearch.BorderStyle = BorderStyle.None;
        _processSearch.BackColor = Theme.Surface;
        _processSearch.TextChanged += (_, _) => { _foldedSearchGroups.Clear(); RenderCatalog(resetScroll: true); };
        commands.Controls.Add(new RoundedField(_processSearch) { Margin = new Padding(0, 0, 10, 0) }, 0, 0);
        var add = MakeButton("添加程序", 110);
        add.Dock = DockStyle.Fill;
        add.Margin = new Padding(0, 3, 7, 3);
        add.Click += (_, _) => ChooseExecutable(null);
        commands.Controls.Add(add, 1, 0);
        _scanButton = MakeButton("重新扫描", 102, primary: true);
        _scanButton.Dock = DockStyle.Fill;
        _scanButton.Margin = new Padding(0, 3, 0, 3);
        _scanButton.Click += (_, _) => RefreshProcessList();
        commands.Controls.Add(_scanButton, 2, 0);
        page.Controls.Add(commands, 0, 1);
        page.Controls.Add(new Label
        {
            Text = "点击 Logo 选择主程序。灰色表示本机尚未检测到。",
            Dock = DockStyle.Fill,
            ForeColor = Theme.Muted,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty,
            AutoEllipsis = true
        }, 0, 2);
        _catalogScroll.Controls.Add(_sheet);
        _catalogFrames.Tick += (_, _) => AdvanceCatalog();
        _catalogScroll.VisibleChanged += (_, _) => { if (_catalogScroll.Visible) _catalogFrames.Start(); };
        _catalogScroll.Resize += (_, _) => LayoutCatalog();
        _catalogScroll.DpiChangedAfterParent += (_, _) => LayoutCatalog();
        page.Controls.Add(_catalogScroll, 0, 3);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _processSummary.Dock = DockStyle.Fill;
        _processSummary.TextAlign = ContentAlignment.MiddleLeft;
        _processSummary.ForeColor = Theme.Muted;
        _processSummary.AutoEllipsis = true;
        _processSummary.Margin = Padding.Empty;
        footer.Controls.Add(_processSummary, 0, 0);
        var credits = new LinkLabel
        {
            Text = "图标来源",
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            LinkColor = Theme.Muted,
            ActiveLinkColor = Theme.Accent,
            LinkBehavior = LinkBehavior.HoverUnderline
        };
        credits.LinkClicked += (_, _) => ShowIconSources();
        footer.Controls.Add(credits, 1, 0);
        page.Controls.Add(footer, 0, 4);
        return page;
    }

    private void ShowIconSources()
    {
        using var dialog = new Form
        {
            Text = "图标来源",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = new Size(404, 155),
            Font = Font,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent
        };
        var label = new LinkLabel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            LinkColor = Theme.Accent,
            Text = "已安装的软件优先使用本机主程序图标。\n目录图标来自 Papirus、Icons8 和各软件厂商。\n\n查看完整来源与许可"
        };
        foreach (var (name, link) in new[] {
            ("Papirus","https://github.com/PapirusDevelopmentTeam/papirus-icon-theme"),
            ("Icons8","https://icons8.com/"),
            ("查看完整来源与许可","https://github.com/epcellic/SteadySave/blob/main/catalog/SOURCES.md") })
            label.Links.Add(label.Text.IndexOf(name, StringComparison.Ordinal), name.Length, link);
        label.LinkClicked += (_, e) =>
        {
            if (e.Link?.LinkData is string url)
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
                catch (Win32Exception) { UpdateStatus("无法打开图标来源页面。"); }
        };
        dialog.Controls.Add(label);
        dialog.ShowDialog(this);
    }

    private async void RefreshProcessList()
    {
        if (_scan is not null) return;
        using var scan = new CancellationTokenSource();
        _scan = scan;
        _scanButton.Enabled = false;
        if (_items.Count == 0)
            RebuildCatalog();
        _processSummary.Text = "正在扫描已安装和运行中的软件…";
        try
        {
            var found = await Task.Run(() => IndustryCatalog.Scan(scan.Token), scan.Token);
            if (IsDisposed || scan.IsCancellationRequested) return;
            _detected = found;
            _scanned = true;
            RebuildCatalog();
            await RefreshRunningApps();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            if (!IsDisposed) _processSummary.Text = "扫描未完成。可重新扫描或点击 Logo 指定主程序。";
        }
        finally
        {
            _scan = null;
            if (!IsDisposed) _scanButton.Enabled = true;
        }
    }

    private void RebuildCatalog()
    {
        var paths = _detected.ToDictionary(app => app.ExePath, StringComparer.OrdinalIgnoreCase);
        foreach (var rule in ManagedRules)
        {
            paths.TryGetValue(rule.ExePath, out var found);
            var product = ProductLibrary.Get(rule.ProductId) ?? ProductLibrary.Get(found?.ProductId)
                ?? IndustryCatalog.MatchImage(rule.ExePath);
            paths[rule.ExePath] = new(product?.Name ?? DisplayName(rule), product?.Category ?? ProductLibrary.Custom,
                rule.ExePath, File.Exists(rule.ExePath), product?.Id);
        }
        _apps = paths.Values.OrderBy(app => app.ExePath, StringComparer.OrdinalIgnoreCase).ToArray();
        bool inheritedRules = false;
        foreach (var app in _apps.Where(app => app.OnDisk && app.ProductId is not null))
        {
            if (!_settings.ProductRules.TryGetValue(app.ProductId!, out var defaults) || defaults is null) continue;
            var rule = RuleFor(app.ExePath);
            foreach (var (kind, enabled) in defaults)
            {
                if ((rule?.IsEnabled(kind) ?? false) == enabled) continue;
                rule ??= NewRule(app.ExePath, app.Name, app.ProductId);
                rule.Set(kind, enabled);
                inheritedRules = true;
            }
        }
        var known = _apps.Where(app => app.ProductId is not null).ToLookup(app => app.ProductId!);
        _items = ProductLibrary.All.Select(product =>
        {
            var copies = known[product.Id].ToArray();
            _settings.PreferredPaths.TryGetValue(product.Id, out var preferred);
            var chosen = copies.FirstOrDefault(app => app.OnDisk && string.Equals(app.ExePath, preferred,
                StringComparison.OrdinalIgnoreCase)) ?? copies.FirstOrDefault(app => app.OnDisk &&
                RuleFor(app.ExePath) is { } r && (r.AutoSave || r.GuardClose || r.GuardShutdown))
                ?? copies.FirstOrDefault(app => app.OnDisk) ?? copies.FirstOrDefault();
            return new CatalogItem(product.Id, product.Name, product.Category, product, copies, chosen);
        }).ToList();
        _items.AddRange(_apps.Where(app => app.ProductId is null)
            .Select(app => new CatalogItem(app.ExePath, app.Name, ProductLibrary.Custom, null, [app], app)));
        RenderCatalog();
        if (inheritedRules) CommitSettings();
    }

    private void SetRunningApps(IReadOnlyList<ProcessEntry> processes)
    {
        var replacement = processes.Where(p => p.ExePath is not null)
            .ToLookup(p => p.ExePath!, p => p.Pid, StringComparer.OrdinalIgnoreCase);
        bool changed = replacement.Count != _running.Count ||
            replacement.Any(group => !group.Order().SequenceEqual(_running[group.Key].Order()));
        _running = replacement;
        if (!changed) return;
        if (_processSearch.Text.Trim().Any(char.IsDigit))
            RenderCatalog();
        else
        {
            foreach (var card in _sections.SelectMany(section => section.Cards))
                card.RefreshStatus(Pids(card.Item));
            UpdateCatalogSummary();
        }
    }

    private IEnumerable<int> Pids(CatalogItem item) => item.Paths.SelectMany(app => _running[app.ExePath]);

    private bool Matches(CatalogItem item, string term)
    {
        bool Contains(string value) => value.Contains(term, StringComparison.OrdinalIgnoreCase);
        return term.Length == 0 || Contains(item.Name) || Contains(item.Category) || item.Product is { } product &&
            (product.Aliases.Any(Contains) || product.Images.Any(Contains)) || item.Paths.Any(app =>
                Contains(app.ExePath) || _running[app.ExePath].Any(pid => Contains(pid.ToString())));
    }

    private void RenderCatalog(bool resetScroll = false)
    {
        int scroll = resetScroll ? 0 : -_catalogScroll.AutoScrollPosition.Y;
        string term = _processSearch.Text.Trim();
        _catalogFrames.Stop();
        _catalogScroll.SuspendLayout();
        _sheet.SuspendLayout();
        try
        {
            _cardTips.RemoveAll();
            foreach (var old in _sheet.Controls.Cast<Control>().ToArray())
                old.Dispose();
            _sections.Clear();
            foreach (var group in _items.Where(item => Matches(item, term)).GroupBy(item => item.Category))
            {
                bool expanded = term.Length == 0 ? _settings.ExpandedCategories.Contains(group.Key)
                    : !_foldedSearchGroups.Contains(group.Key);
                var section = new CatalogSection(group.Key, group.ToArray(), expanded);
                section.Header.Click += (_, _) => ToggleSection(section);
                section.Header.TabIndex = _sections.Count * 2;
                section.Body.TabIndex = section.Header.TabIndex + 1;
                _sections.Add(section);
                _sheet.Controls.AddRange([section.Header, section.Body]);
            }
            LayoutCatalog();
        }
        finally
        {
            _sheet.ResumeLayout(false);
            _catalogScroll.ResumeLayout(true);
        }
        _catalogScroll.AutoScrollPosition = new Point(0, scroll);
        _catalogFrames.Start();
        UpdateCatalogSummary();
    }

    private void ToggleSection(CatalogSection section)
    {
        section.Toggle();
        string name = section.Header.Text;
        if (_processSearch.Text.Trim().Length == 0)
        {
            if (section.Header.Expanded) _settings.ExpandedCategories.Add(name);
            else _settings.ExpandedCategories.Remove(name);
            SaveSettings();
        }
        else if (section.Header.Expanded) _foldedSearchGroups.Remove(name);
        else _foldedSearchGroups.Add(name);
        PlaceSections();
        _catalogFrames.Start();
    }

    private void LayoutCatalog()
    {
        if (_layingOutCatalog) return;
        _layingOutCatalog = true;
        try
        {
            int dpi = _catalogScroll.DeviceDpi;
            _catalogWidth = Math.Max(1, _catalogScroll.Width - SystemInformation.VerticalScrollBarWidth - Theme.Px(3, dpi));
            foreach (var section in _sections)
                section.Measure(_catalogWidth, dpi, _foldedCards);
            PlaceSections();
        }
        finally { _layingOutCatalog = false; }
    }

    private void PlaceSections()
    {
        int headerHeight = Theme.Px(39, _catalogScroll.DeviceDpi);
        int gap = Theme.Px(9, _catalogScroll.DeviceDpi);
        int y = 0;
        _sheet.SuspendLayout();
        foreach (var section in _sections)
        {
            section.Header.SetBounds(0, y, _catalogWidth, headerHeight);
            y += headerHeight + gap;
            int height = (int)Math.Round(section.FullHeight * section.Fraction);
            section.Body.SetBounds(0, y, _catalogWidth, height);
            section.Body.Visible = height > 0;
            y += height;
        }
        _sheet.Size = new Size(_catalogWidth, y);
        _sheet.ResumeLayout(false);
    }

    private void AdvanceCatalog()
    {
        if (!Visible || !_appsPageShown) { _catalogFrames.Stop(); return; }
        long now = Environment.TickCount64;
        if (_sections.Any(section => section.Moving))
        {
            foreach (var section in _sections) section.Advance(now);
            PlaceSections();
        }
        // Prioritize groups on screen. Yield to input and painting between batches of native controls.
        int top = -_catalogScroll.AutoScrollPosition.Y;
        int bottom = top + _catalogScroll.ClientSize.Height;
        long started = Stopwatch.GetTimestamp();
        foreach (var section in _sections.Where(s => s.Header.Expanded && s.Cards.Count < s.Items.Length)
            .OrderBy(s => s.Body.Top > bottom || s.Body.Top + s.FullHeight < top))
        {
            while (section.Cards.Count < section.Items.Length)
            {
                AddProductCard(section);
                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 6) return;
            }
        }
        if (!_sections.Any(section => section.Moving)) _catalogFrames.Stop();
    }

    private void AddProductCard(CatalogSection section)
    {
        int index = section.Cards.Count;
        var item = section.Items[index];
        var card = new ProductCard(item, _artwork.For(item), kind => CurrentRule(item, kind),
            _foldedCards.Contains(item.Key), _cardTips, () => ChooseExecutable(item), () => Launch(item),
            button => ShowPaths(item, button), folded =>
            {
                if (folded) _foldedCards.Add(item.Key);
                else _foldedCards.Remove(item.Key);
                section.Measure(_catalogWidth, _catalogScroll.DeviceDpi, _foldedCards);
                PlaceSections();
            }, (kind, on) => ChangeRule(item, kind, on));
        card.TabIndex = index;
        card.Bounds = section.Slots[index];
        card.RefreshStatus(Pids(item));
        section.Cards.Add(card);
        section.Body.Controls.Add(card);
        if (item.Selected is { OnDisk: true } app) SetLocalLogo(card, app.ExePath);
    }

    private async void SetLocalLogo(ProductCard card, string path)
    {
        var mark = await _icons.FindAsync(path);
        if (mark is not null && !card.IsDisposed && !_exiting) card.SetLogo(mark);
    }

    private void UpdateCatalogSummary()
    {
        if (_scan is not null && !_scanned) return;
        string term = _processSearch.Text.Trim();
        _processSummary.Text = term.Length == 0 ? $"{_items.Count} 款软件 · 已安装 {_items.Count(x => x.Available)} 款"
            : _sections.Count == 0 ? "未找到匹配的软件，可用「添加程序」补充。" : $"匹配 {_items.Count(item => Matches(item, term))} 款软件";
    }

    private void ShowPaths(CatalogItem item, Control anchor)
    {
        var menu = new ContextMenuStrip();
        foreach (var copy in item.Paths)
        {
            var option = new ToolStripMenuItem(copy.ExePath) { Checked = copy == item.Selected, Enabled = copy.OnDisk };
            option.Click += (_, _) =>
            {
                _settings.PreferredPaths[item.Key] = copy.ExePath;
                SaveSettings();
                RebuildCatalog();
            };
            menu.Items.Add(option);
        }
        menu.Closed += (_, _) => menu.Dispose();
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    private CheckState CurrentRule(CatalogItem item, RuleKind kind)
    {
        var copies = item.Paths.Where(app => app.OnDisk || !item.Available).ToArray();
        int enabled = copies.Count(app => RuleFor(app.ExePath)?.IsEnabled(kind) == true);
        return enabled == 0 ? CheckState.Unchecked : enabled == copies.Length ? CheckState.Checked : CheckState.Indeterminate;
    }

    private void ChangeRule(CatalogItem item, RuleKind kind, bool on)
    {
        if (item.Selected is not { OnDisk: true } app) return;
        if (!File.Exists(app.ExePath)) { RefreshProcessList(); return; }
        if (item.Product is { } product)
        {
            if (!_settings.ProductRules.TryGetValue(product.Id, out var rules) || rules is null)
                _settings.ProductRules[product.Id] = rules = new();
            rules[kind] = on;
        }
        foreach (var copy in item.Paths)
            (RuleFor(copy.ExePath) ?? NewRule(copy.ExePath, item.Name, item.Product?.Id)).Set(kind, on);
        CommitSettings();
    }

    private AppRule NewRule(string path, string name, string? id)
    {
        var rule = new AppRule { ExePath = path, Name = name, ProductId = id };
        _settings.Rules.Add(rule);
        return rule;
    }

    private void ChooseExecutable(CatalogItem? item)
    {
        using var chooser = new OpenFileDialog
        {
            Title = item is null ? "添加本机程序" : $"为 {item.Name} 选择主程序",
            Filter = "Windows 主程序 (*.exe)|*.exe",
            CheckFileExists = true,
            RestoreDirectory = true
        };
        if (item?.Selected is { } selected && Path.GetDirectoryName(selected.ExePath) is { } dir && Directory.Exists(dir))
            chooser.InitialDirectory = dir;
        if (chooser.ShowDialog(this) == DialogResult.OK)
            BindExecutable(item, chooser.FileName);
    }

    private bool BindExecutable(CatalogItem? item, string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path) ||
            IndustryCatalog.IsSystemProgram(path) || string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
        {
            UpdateStatus("请选择本机软件的 .exe 主程序。");
            return false;
        }
        path = Path.GetFullPath(path);
        var existing = RuleFor(path);
        var detected = _detected.FirstOrDefault(app => string.Equals(app.ExePath, path, StringComparison.OrdinalIgnoreCase));
        var known = ProductLibrary.Get(existing?.ProductId) ?? ProductLibrary.Get(detected?.ProductId) ?? IndustryCatalog.MatchImage(path);
        if (item is not null && known is not null && item.Product?.Id != known.Id)
        {
            UpdateStatus($"此路径属于 {known.Name}。请在对应的卡片中设置。");
            return false;
        }
        var product = item?.Product ?? known;
        string name = product?.Name ?? item?.Name ?? existing?.Name ?? ReadProgramName(path);
        var rule = existing ?? NewRule(path, name, product?.Id);
        rule.Name = name;
        rule.ProductId = product?.Id;
        if (item?.Selected is { } previous && !string.Equals(path, previous.ExePath, StringComparison.OrdinalIgnoreCase) &&
            (item.Product is null || !previous.OnDisk) && RuleFor(previous.ExePath) is { } old)
        {
            if (existing is null)
            {
                rule.AutoSave = old.AutoSave;
                rule.GuardClose = old.GuardClose;
                rule.GuardShutdown = old.GuardShutdown;
            }
            _settings.Rules.Remove(old);
        }
        if (product is not null)
            _settings.PreferredPaths[product.Id] = path;
        else
        {
            using var localIcon = AppIconCache.Extract(path);
            if (localIcon is not null) SettingsStore.RememberCustomIcon(path, localIcon);
        }
        string category = product?.Category ?? ProductLibrary.Custom;
        if (!_settings.ExpandedCategories.Contains(category))
            _settings.ExpandedCategories.Add(category);
        if (item is null) _processSearch.Text = name;
        RebuildCatalog();
        CommitSettings();
        UpdateStatus($"已绑定 {name} · {path}");
        return true;
    }

    private static string ReadProgramName(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription.Trim();
            if (!string.IsNullOrWhiteSpace(info.ProductName)) return info.ProductName.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { }
        return Path.GetFileNameWithoutExtension(path);
    }

    private void Launch(CatalogItem item)
    {
        if (item.Selected is not { OnDisk: true } app) return;
        if (!File.Exists(app.ExePath))
        {
            UpdateStatus("主程序已移动，请点击 Logo 重新选择。");
            RefreshProcessList();
            return;
        }
        try
        {
            using var process = Process.Start(new ProcessStartInfo(app.ExePath)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(app.ExePath)!
            });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            UpdateStatus($"未能打开 {item.Name}。{ex.Message}");
        }
    }
}
