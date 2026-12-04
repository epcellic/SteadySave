using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace CtrlSSaveAssistant;

internal sealed partial class MainForm
{
    private readonly AppSettings _settings;
    private readonly System.Windows.Forms.Timer _focusTimer = new() { Interval = 250 };
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 80 };
    private readonly SaveCadence _cadence = new();
    private readonly AppIconCache _icons = new();
    private readonly Dictionary<nint, DialogProbe> _dialogProbes = new();
    private Icon _windowArtwork = null!;
    private Icon _trayArtwork = null!;
    private SaveOrb _floating = null!;
    private StatusPopup _notice = null!;
    private NotifyIcon _tray = null!;
    private RiskMonitor? _risk;
    private SaveTarget? _lastWindow;
    private ProcessEntry? _focusedProcess;
    private int _focusedPid;
    private long _nextProcessRefresh;
    private long _holdOrbUntil;
    private bool _countdownShown;
    private bool _exiting;
    private bool _closePromptOpen;
    private bool _reviewOpen;
    private bool _reviewQueued;
    private long _allowShutdownUntil;

    private void InitializeRuntime()
    {
        _windowArtwork = LoadArtwork(SystemInformation.IconSize);
        Icon = _windowArtwork;
        _ = Handle;
        _notice = new StatusPopup();
        _floating = new SaveOrb(_settings, SaveActiveWindow, SaveSettings, ShowFromTray);
        _focusTimer.Tick += (_, _) => OnDesktopTick();
        _saveTimer.Tick += (_, _) => OnSaveTimer();
        CaptureForeground();
        _focusTimer.Start();

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("打开设置", null, (_, _) => ShowFromTray());
        trayMenu.Items.Add("发送 Ctrl+S", null, (_, _) => SaveActiveWindow());
        trayMenu.Items.Add("保存后关机…", null, (_, _) => ReviewShutdown(startShutdown: true));
        trayMenu.Items.Add("查看执行记录", null, (_, _) => OpenActivityLog());
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("退出助手", null, (_, _) =>
        {
            _exiting = true;
            Close();
        });
        _trayArtwork = LoadArtwork(SystemInformation.SmallIconSize);
        _tray = new NotifyIcon
        {
            Icon = _trayArtwork,
            Text = "Ctrl+S 保存助手",
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => ShowFromTray();
        Shown += (_, _) => ApplySettings();
    }

    private static Icon LoadArtwork(Size size)
    {
        using var resource = typeof(MainForm).Assembly.GetManifestResourceStream("SteadySave.ico")
            ?? throw new InvalidOperationException("缺少 SteadySave 图标资源。");
        return new Icon(resource, size);
    }

    private void ShowFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
    }

    private void SaveSettings()
    {
        try
        {
            SettingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UpdateStatus("设置写入失败。本次运行仍使用当前设置。");
        }
    }

    private void ApplySettings()
    {
        bool scheduleEnabled = _settings.Enabled && ManagedRules.Any(rule => rule.AutoSave);
        if (_cadence.Configure(scheduleEnabled, _settings.IntervalSeconds, _settings.CountdownSeconds))
            CancelCountdown();
        _saveTimer.Enabled = scheduleEnabled;
        if (!_saveTimer.Enabled)
            CancelCountdown();
        _floating.ApplySettings();
        if (!_settings.ShowNotifications)
            _notice.HideResult();
        _ = RefreshRunningApps();
        UpdateOrb(Environment.TickCount64);

        if (_settings.WatchRisk && _risk is null)
        {
            SetRiskStatus("正在连接本机审计日志…");
            _risk = new RiskMonitor(
                signal => OnUiThread(() => OnRisk(signal)),
                status => OnUiThread(() =>
                {
                    if (_settings.WatchRisk)
                        SetRiskStatus(status);
                }));
        }
        else if (!_settings.WatchRisk)
        {
            _risk?.Dispose();
            _risk = null;
            SetRiskStatus("风险预警已关闭。");
        }
    }

    private void OnUiThread(Action action)
    {
        if (!IsHandleCreated || IsDisposed || _exiting)
            return;
        try
        {
            BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // The form closed while the event was being delivered.
        }
    }

    private void CaptureForeground()
    {
        nint window = NativeDesktop.Foreground;
        int pid = NativeDesktop.OwnerPid(window);
        if (_focusedPid != pid)
        {
            _focusedPid = pid;
            _focusedProcess = pid > 0 && pid != Environment.ProcessId ? ProcessCatalog.Find(pid) : null;
        }
        if (pid == Environment.ProcessId)
            return;

        if (_focusedProcess?.ExePath is { } path && ManagedProgramName(path) is { } name)
        {
            if (NativeDesktop.IsUsableWindow(window))
                _lastWindow = new SaveTarget(window, pid, path, name);
            else if (_lastWindow?.Pid != pid)
                _lastWindow = null;
        }
        else
        {
            _lastWindow = null;
        }
    }

    private void OnDesktopTick()
    {
        CaptureForeground();
        long now = Environment.TickCount64;
        if (now >= _nextProcessRefresh)
            _ = RefreshRunningApps();
        CheckSaveDialogs(now);
        UpdateOrb(now);
    }

    private Task _runningRefresh = Task.CompletedTask;
    private IReadOnlyList<IndustryApp>? _refreshingApps;

    private Task RefreshRunningApps()
    {
        _nextProcessRefresh = Environment.TickCount64 + 2200;
        if (!_appsPageShown || !Visible) return Task.CompletedTask;
        if (!_runningRefresh.IsCompleted && ReferenceEquals(_apps, _refreshingApps)) return _runningRefresh;
        _refreshingApps = _apps;
        return _runningRefresh = ReadRunningApps(_apps);
    }

    private async Task ReadRunningApps(IReadOnlyList<IndustryApp> apps)
    {
        try
        {
            var running = await Task.Run(() => ProcessCatalog.ScanPaths(apps.Where(app => app.OnDisk).Select(app => app.ExePath)));
            if (!_exiting && !IsDisposed && ReferenceEquals(apps, _apps))
                SetRunningApps(running);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            // Keep the last snapshot until the next poll when a process exits or is inaccessible.
        }
    }

    private void UpdateOrb(long now)
    {
        string? path = _focusedProcess?.ExePath;
        string? name = ManagedProgramName(path);
        if (name is null)
            path = null;
        _floating.SetDisplay(_settings.ShowFloating ? _icons.ForDisplay(path) : null, name, _cadence.Progress(path, now));
        _floating.Peek(_countdownShown || now < _holdOrbUntil);
    }

    private void OnSaveTimer()
    {
        long now = Environment.TickCount64;
        var target = !_closePromptOpen && !_reviewOpen && !_reviewQueued ? ForegroundSaveTarget() : null;
        if (target is not null && !NativeDesktop.ReadyForCountdown(target.Window, target.Pid))
            target = null;
        SaveFrame frame = _cadence.Advance(target, now);
        if (target is not null && frame.Seconds > 0)
        {
            _countdownShown = true;
            _floating.Peek(true);
            _notice.Countdown(target.Name, frame.Seconds, frame.RemainingFraction, _floating.PopupAnchor);
        }
        else
        {
            CancelCountdown();
            if (target is not null && frame.Send)
                SendSave(target.Window, new ProcessEntry(target.Name, target.ExePath, target.Pid), timed: true);
        }
        UpdateOrb(now);
    }

    private void CancelCountdown()
    {
        _countdownShown = false;
        _notice.CancelCountdown();
    }

    private SaveTarget? ForegroundSaveTarget()
    {
        nint window = NativeDesktop.Foreground;
        int pid = NativeDesktop.OwnerPid(window);
        if (pid <= 0 || pid == Environment.ProcessId || !NativeDesktop.IsUsableWindow(window))
            return null;
        var process = _focusedProcess?.Pid == pid ? _focusedProcess : ProcessCatalog.Find(pid);
        if (process?.ExePath is not { } path || RuleFor(path) is not { AutoSave: true } rule)
            return null;
        return new SaveTarget(window, pid, path, DisplayName(rule));
    }

    private void SaveForegroundIfAllowed()
    {
        if (ForegroundSaveTarget() is { } target)
            NativeDesktop.TrySendSave(target.Window, out _);
    }

    private void SaveActiveWindow()
    {
        CaptureForeground();
        nint window = NativeDesktop.Foreground;
        int pid = NativeDesktop.OwnerPid(window);
        if (pid == Environment.ProcessId && _lastWindow is { } previous &&
            NativeDesktop.OwnerPid(previous.Window) == previous.Pid &&
            string.Equals(ProcessCatalog.Find(previous.Pid)?.ExePath, previous.ExePath, StringComparison.OrdinalIgnoreCase) &&
            NativeDesktop.Activate(previous.Window))
        {
            window = previous.Window;
            pid = previous.Pid;
        }

        var process = pid > 0 && pid != Environment.ProcessId ? ProcessCatalog.Find(pid) : null;
        if (process is null || ManagedProgramName(process.ExePath) is null)
            SetNotice("请切到软件的工作窗口，或先在「行业软件」添加主程序。", attention: true);
        else
            SendSave(window, process);
    }

    private void SendSave(nint window, ProcessEntry process, bool timed = false)
    {
        if (timed)
            _cadence.FinishCycle(process.ExePath, Environment.TickCount64);
        var current = ProcessCatalog.Find(process.Pid);
        if (current is null || NativeDesktop.OwnerPid(window) != process.Pid ||
            !string.Equals(current.ExePath, process.ExePath, StringComparison.OrdinalIgnoreCase))
        {
            SetNotice("未发送 Ctrl+S。目标窗口已变化。", attention: true);
            return;
        }
        if (ManagedProgramName(current.ExePath) is not { } name)
        {
            SetNotice("请切到已识别或已添加的行业软件。", attention: true);
            return;
        }
        bool sent = NativeDesktop.TrySendSave(window, out string notice);
        if (!sent)
        {
            SetNotice($"{name} · {notice}", attention: true);
            return;
        }
        long now = Environment.TickCount64;
        _cadence.FinishCycle(current.ExePath, now);
        _holdOrbUntil = now + 1250;
        _floating.Peek(true);
        _floating.Flash();
        string message = $"已向 {name} 发送 Ctrl+S";
        UpdateStatus(message);
        Record(message);
        if (_settings.ShowNotifications)
            _notice.Sent(name, _floating.PopupAnchor);
        _dialogProbes[window] = new DialogProbe(process.Pid, name, now + 3400);
    }

    private string? ManagedProgramName(string? path)
    {
        if (path is null || IndustryCatalog.IsSystemProgram(path))
            return null;
        if (RuleFor(path) is { } rule)
            return DisplayName(rule);
        return IndustryCatalog.ProductName(path) ??
            _apps.FirstOrDefault(app => string.Equals(app.ExePath, path, StringComparison.OrdinalIgnoreCase))?.Name;
    }

    private void CheckSaveDialogs(long now)
    {
        if (_dialogProbes.Count == 0)
            return;
        foreach (var (window, probe) in _dialogProbes.ToArray())
        {
            if (now > probe.Until)
                _dialogProbes.Remove(window);
            else if (NativeDesktop.SaveDialogFor(window, probe.Pid) != 0)
            {
                _dialogProbes.Remove(window);
                string text = $"{probe.Name} 在发送 Ctrl+S 后弹出了对话框，请返回软件处理。";
                if (_settings.ShowNotifications)
                    _notice.Attention("保存需要确认", text, _floating.PopupAnchor,
                        () => NativeDesktop.BringSaveDialogForward(window, probe.Pid));
                UpdateStatus(text);
                Record(text);
            }
        }
    }

    private void SetNotice(string message, bool attention = false)
    {
        UpdateStatus(message);
        Record(message);
        if (_settings.ShowNotifications)
        {
            if (attention)
                _notice.Attention("请检查保存状态", message, _floating.PopupAnchor);
            else
                _notice.Display(message, _floating.PopupAnchor);
        }
    }

    private static void Record(string message)
    {
        try
        {
            SettingsStore.Log(message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unavailable activity log must not interrupt saving or closing decisions.
        }
    }

    private void OpenActivityLog()
    {
        if (!File.Exists(SettingsStore.LogPath))
        {
            UpdateStatus("还没有执行记录。");
            return;
        }
        try
        {
            using var log = Process.Start(new ProcessStartInfo(SettingsStore.LogPath) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            UpdateStatus("无法打开执行记录。");
        }
    }

    private IEnumerable<AppRule> ManagedRules => _settings.Rules.Where(rule => !IndustryCatalog.IsSystemProgram(rule.ExePath));

    private AppRule? RuleFor(string? path) => path is null || IndustryCatalog.IsSystemProgram(path)
        ? null : _settings.Rules.Find(rule => string.Equals(rule.ExePath, path, StringComparison.OrdinalIgnoreCase));

    private void OnRisk(RiskSignal signal)
    {
        if (!_settings.WatchRisk)
            return;
        var target = signal.ProcessId is int pid ? ProcessCatalog.Find(pid) : null;
        var rule = target is not null
            ? RuleFor(target.ExePath)
            : ManagedRules.FirstOrDefault(candidate => candidate.GuardClose &&
                !string.IsNullOrEmpty(signal.ImageName) &&
                string.Equals(Path.GetFileName(candidate.ExePath), signal.ImageName, StringComparison.OrdinalIgnoreCase));
        if (rule?.GuardClose != true)
            return;
        SetNotice($"发现关闭风险 · taskkill 指向 {DisplayName(rule)}。请检查并保存。", attention: true);
    }

    internal int HandleCommand(Command command)
    {
        if (command.Action == "show")
        {
            ShowFromTray();
            return 0;
        }
        if (command.Action != "close" || command.Pid <= 0 || command.Pid == Environment.ProcessId)
            return 64;

        using var lifetime = ProcessCatalog.OpenForLifetime(command.Pid);
        if (lifetime.IsInvalid || !ProcessCatalog.IsRunning(lifetime))
            return 4;

        var target = ProcessCatalog.Find(command.Pid);
        var rule = RuleFor(target?.ExePath);
        if (target is null || rule is null || !ProcessCatalog.InCurrentSession(target.Pid))
            return 4;

        nint window = NativeDesktop.WindowsFor(target.Pid, includeUnavailable: rule.GuardClose).FirstOrDefault();
        if (window == 0 && !rule.GuardClose)
            return 4;

        if (rule.GuardClose)
        {
            if (_closePromptOpen || _reviewOpen)
                return 2;
            _closePromptOpen = true;
            CancelCountdown();
            try
            {
                string name = DisplayName(rule);
                Record($"已拦截通过助手发出的关闭请求 · {name} (PID {target.Pid})");
                using var dialog = new CloseReview(name, target.Pid);
                var choice = dialog.ShowDialog();
                if (choice == DialogResult.Retry)
                {
                    if (StillSameProcess(lifetime, target))
                        NativeDesktop.Activate(window);
                    return 2;
                }
                if (choice != DialogResult.OK)
                    return 2;
            }
            finally
            {
                _closePromptOpen = false;
            }
        }

        if (!StillSameProcess(lifetime, target) || !NativeDesktop.TryCloseNormally(window, target.Pid))
        {
            SetNotice($"{DisplayName(rule)} · 无法发送正常关闭请求。");
            return 4;
        }

        SetNotice($"{DisplayName(rule)} · 已提交正常关闭请求。");
        return 0;
    }

    private static bool StillSameProcess(SafeProcessHandle lifetime, ProcessEntry target) =>
        ProcessCatalog.IsRunning(lifetime) && string.Equals(target.ExePath, ProcessCatalog.Find(target.Pid)?.ExePath,
            StringComparison.OrdinalIgnoreCase);

    private static string DisplayName(AppRule rule) =>
        string.IsNullOrWhiteSpace(rule.Name) ? Path.GetFileName(rule.ExePath) : rule.Name;

    private IReadOnlyList<ProcessEntry> RunningRules(bool includeAutoSave = false)
    {
        var paths = ManagedRules.Where(rule => rule.GuardShutdown || (includeAutoSave && rule.AutoSave))
            .Select(rule => rule.ExePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (paths.Count == 0)
            return [];

        return ProcessCatalog.ScanPaths(paths);
    }

    protected override void WndProc(ref Message message)
    {
        const int QueryEndSession = 0x11;
        const int EndSession = 0x16;

        if (message.Msg == QueryEndSession && message.LParam == 0 && !_exiting && _tray is not null)
        {
            if (_allowShutdownUntil > Environment.TickCount64)
            {
                _allowShutdownUntil = 0;
                NativeDesktop.ShutdownBlockReasonDestroy(Handle);
            }
            else if (RunningRules().Count != 0)
            {
                if (!Visible || WindowState == FormWindowState.Minimized)
                {
                    WindowState = FormWindowState.Normal;
                    Show();
                }
                NativeDesktop.ShutdownBlockReasonCreate(Handle, "工程软件仍在运行。请取消关机并先保存。");
                if (!_reviewQueued && !_reviewOpen)
                {
                    _reviewQueued = true;
                    BeginInvoke(() =>
                    {
                        _reviewQueued = false;
                        ReviewShutdown(startShutdown: false);
                    });
                }
                message.Result = 0;
                return;
            }
            else if (_settings.Enabled)
            {
                SaveForegroundIfAllowed();
            }
        }

        if (message.Msg == EndSession && message.WParam == 0 && IsHandleCreated)
            NativeDesktop.ShutdownBlockReasonDestroy(Handle);

        base.WndProc(ref message);
    }

    private void ReviewShutdown(bool startShutdown)
    {
        if (_reviewOpen || _exiting)
            return;
        var targets = RunningRules(includeAutoSave: startShutdown);
        if (targets.Count == 0 && !startShutdown)
            return;

        _reviewOpen = true;
        CancelCountdown();
        try
        {
            using var review = new ShutdownReview(targets, startShutdown, SaveSelectedBeforeShutdown);
            if (review.ShowDialog() != DialogResult.OK)
                return;

            _allowShutdownUntil = Environment.TickCount64 + 90_000;
            NativeDesktop.ShutdownBlockReasonDestroy(Handle);
            if (startShutdown)
                StartNormalShutdown();
            else
                SetNotice("已允许下一次关机或重启。请在 Windows 中重新发起。");
        }
        finally
        {
            _reviewOpen = false;
            if (_allowShutdownUntil == 0)
                NativeDesktop.ShutdownBlockReasonDestroy(Handle);
        }
    }

    private void SaveSelectedBeforeShutdown(ProcessEntry target)
    {
        using var lifetime = ProcessCatalog.OpenForLifetime(target.Pid);
        if (!lifetime.IsInvalid && StillSameProcess(lifetime, target))
        {
            nint window = NativeDesktop.WindowsFor(target.Pid).FirstOrDefault();
            if (NativeDesktop.Activate(window))
            {
                SendSave(window, target);
                return;
            }
        }
        SetNotice($"{target.Name} · 请切到工程窗口手动确认保存。");
    }

    private async void StartNormalShutdown()
    {
        try
        {
            using var command = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
                Arguments = "/s /t 0",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (command is not null)
            {
                await command.WaitForExitAsync();
                if (command.ExitCode == 0)
                    return;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // A failed native shutdown request should remove the temporary exception.
        }
        _allowShutdownUntil = 0;
        if (!IsDisposed)
            SetNotice("未能发起关机。请检查 Windows 权限后再试。");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _exiting = true;
        _saveTimer.Dispose();
        _focusTimer.Dispose();
        _catalogFrames.Dispose();
        _risk?.Dispose();
        _floating.Dispose();
        _notice.Dispose();
        _icons.Dispose();
        _artwork.Dispose();
        _cardTips.Dispose();
        _scan?.Cancel();
        _tray.ContextMenuStrip?.Dispose();
        _tray.Dispose();
        base.OnFormClosed(e);
        _trayArtwork.Dispose();
        _windowArtwork.Dispose();
    }

    private sealed record DialogProbe(int Pid, string Name, long Until);
}
