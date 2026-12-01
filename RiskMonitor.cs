using System;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace CtrlSSaveAssistant;

internal sealed record RiskSignal(string? ImageName, int? ProcessId);

internal sealed class RiskMonitor : IDisposable
{
    private readonly Action<RiskSignal> _onRisk;
    private readonly Action<string> _onStatus;
    private EventLogWatcher? _watcher;
    private int _disposed;

    public RiskMonitor(Action<RiskSignal> onRisk, Action<string> onStatus)
    {
        _onRisk = onRisk;
        _onStatus = onStatus;
        _ = Task.Run(Subscribe);
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    private void Subscribe()
    {
        if (TrySubscribe("Microsoft-Windows-Sysmon/Operational", 1, "Image",
                "已连接 Sysmon，监测日志中可识别的强制关闭命令。") ||
            TrySubscribe("Security", 4688, "NewProcessName",
                "已连接安全日志，监测依赖已启用的进程命令行审计。"))
        {
            return;
        }

        ReportStatus("关闭风险监测未连接。当前无法订阅 Sysmon 或 Windows 安全日志。");
    }

    private bool TrySubscribe(string log, int eventId, string imageField, string status)
    {
        if (IsDisposed)
        {
            return false;
        }

        EventLogWatcher? watcher = null;
        var statusGate = new object();
        var subscriptionFailed = false;
        try
        {
            using var configuration = new EventLogConfiguration(log);
            if (!configuration.IsEnabled)
            {
                return false;
            }

            var query = new EventLogQuery(log, PathType.LogName, $"*[System[EventID={eventId}]]");
            watcher = new EventLogWatcher(query, bookmark: null, readExistingEvents: false);
            watcher.EventRecordWritten += (_, args) =>
            {
                if (args.EventException is not null)
                {
                    lock (statusGate)
                    {
                        subscriptionFailed = true;
                        ReportStatus("关闭风险监测暂不可用，Windows 日志订阅返回异常。");
                    }
                }

                ReadEvent(args.EventRecord, imageField);
            };
            watcher.Enabled = true;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or
            SecurityException or PlatformNotSupportedException)
        {
            watcher?.Dispose();
            return false;
        }

        bool subscribed;
        lock (statusGate)
        {
            subscribed = !subscriptionFailed;
            if (subscribed)
            {
                Interlocked.Exchange(ref _watcher, watcher);
                ReportStatus(status);
            }
        }

        if (!subscribed)
        {
            watcher.Dispose();
            return false;
        }

        if (IsDisposed)
        {
            Interlocked.Exchange(ref _watcher, null)?.Dispose();
        }

        return true;
    }

    private void ReadEvent(EventRecord? record, string imageField)
    {
        using (record)
        {
            if (record is null || IsDisposed)
            {
                return;
            }

            RiskSignal? signal;
            try
            {
                var root = XElement.Parse(record.ToXml());
                XNamespace ns = root.Name.Namespace;
                var fields = root.Element(ns + "EventData")?.Elements(ns + "Data");
                if (fields is null)
                {
                    return;
                }

                var image = fields.FirstOrDefault(field => (string?)field.Attribute("Name") == imageField)?.Value;
                if (!string.Equals(Path.GetFileName(image), "taskkill.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                var commandLine = fields.FirstOrDefault(field => (string?)field.Attribute("Name") == "CommandLine")?.Value;
                signal = ParseTaskkillCommand(commandLine);
            }
            catch (Exception ex) when (ex is EventLogException or XmlException)
            {
                return;
            }

            if (signal is not null && !IsDisposed)
            {
                _onRisk(signal);
            }
        }
    }

    internal static RiskSignal? ParseTaskkillCommand(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        var argv = CommandLineToArgvW(commandLine, out var count);
        if (argv == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            // Only accept one explicit local target with /F and an optional /T.
            if (count is not (4 or 5))
            {
                return null;
            }

            RiskSignal? target = null;
            var forced = false;
            var includeChildren = false;
            for (var i = 1; i < count; i++)
            {
                var option = ArgumentAt(argv, i).ToUpperInvariant();
                switch (option)
                {
                    case "/F" when !forced:
                        forced = true;
                        break;
                    case "/T" when !includeChildren:
                        includeChildren = true;
                        break;
                    case "/PID" when target is null && i + 1 < count:
                        if (!int.TryParse(ArgumentAt(argv, ++i), NumberStyles.None,
                                CultureInfo.InvariantCulture, out var processId) || processId <= 0)
                        {
                            return null;
                        }

                        target = new RiskSignal(null, processId);
                        break;
                    case "/IM" when target is null && i + 1 < count:
                        var imageName = ArgumentAt(argv, ++i);
                        if (imageName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                            !imageName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            return null;
                        }

                        target = new RiskSignal(imageName, null);
                        break;
                    default:
                        return null;
                }
            }

            return forced ? target : null;
        }
        finally
        {
            _ = LocalFree(argv);
        }
    }

    private static string ArgumentAt(IntPtr argv, int index) =>
        Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, index * IntPtr.Size)) ?? string.Empty;

    private void ReportStatus(string status)
    {
        if (!IsDisposed)
        {
            _onStatus(status);
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
        var watcher = Interlocked.Exchange(ref _watcher, null);
        if (watcher is not null)
        {
            _ = Task.Run(watcher.Dispose);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int argumentCount);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
