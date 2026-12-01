using System.Text.Json;

namespace CtrlSSaveAssistant;

internal sealed class AppSettings
{
    public bool Enabled { get; set; }
    public int IntervalMinutes { get; set; } = 10;
    public int CountdownSeconds { get; set; } = 3;
    public bool ShowFloating { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool WatchRisk { get; set; }
    public List<AppRule> Rules { get; set; } = [];
    public int? FloatingX { get; set; }
    public int? FloatingY { get; set; }
    public int FloatingWidth { get; set; } = 64;
    public int FloatingOpacity { get; set; } = 100;
    public bool FloatingTopmost { get; set; } = true;
    public bool DockAtEdge { get; set; } = true;
    public DockEdge FloatingDock { get; set; }
}

internal sealed class AppRule
{
    public string ExePath { get; set; } = "";
    public string Name { get; set; } = "";
    public bool AutoSave { get; set; }
    public bool GuardClose { get; set; }
    public bool GuardShutdown { get; set; }
}

internal static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CtrlSSaveAssistant");
    private static readonly string SettingsPath = Path.Combine(DirectoryPath, "settings.json");
    internal static readonly string LogPath = Path.Combine(DirectoryPath, "activity.log");

    internal static AppSettings Load()
    {
        if (!File.Exists(SettingsPath))
            return new AppSettings();

        var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions)
            ?? throw new InvalidDataException("设置文件内容为空。");
        settings.IntervalMinutes = Math.Clamp(settings.IntervalMinutes, 1, 1440);
        settings.CountdownSeconds = Math.Clamp(settings.CountdownSeconds, 0, 10);
        settings.FloatingWidth = Math.Clamp(settings.FloatingWidth, 36, 240);
        settings.FloatingOpacity = Math.Clamp(settings.FloatingOpacity, 50, 100);
        if (!Enum.IsDefined(settings.FloatingDock))
            settings.FloatingDock = DockEdge.None;
        settings.Rules = (settings.Rules ?? []).Where(rule =>
                rule is not null && !string.IsNullOrWhiteSpace(rule.ExePath) &&
                Path.IsPathFullyQualified(rule.ExePath))
            .DistinctBy(rule => rule.ExePath, StringComparer.OrdinalIgnoreCase).ToList();
        return settings;
    }

    internal static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(DirectoryPath);
        string temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temporaryPath, SettingsPath, overwrite: true);
    }

    internal static void Log(string message)
    {
        Directory.CreateDirectory(DirectoryPath);
        if (File.Exists(LogPath) && new FileInfo(LogPath).Length >= 256 * 1024)
            File.Move(LogPath, LogPath + ".old", overwrite: true);
        File.AppendAllText(LogPath, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  {message}{Environment.NewLine}");
    }
}
