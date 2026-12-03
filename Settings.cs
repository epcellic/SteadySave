using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace CtrlSSaveAssistant;

internal enum DurationUnit { Seconds, Minutes, Hours }

internal static class SaveInterval
{
    internal const int MinimumSeconds = 3;
    internal const int MaximumSeconds = 86_400;
    internal const int DefaultSeconds = 600;

    internal static int SecondsPerUnit(DurationUnit unit) => unit switch
    {
        DurationUnit.Minutes => 60,
        DurationUnit.Hours => 3600,
        _ => 1
    };

    internal static int MinimumAmount(DurationUnit unit) => unit == DurationUnit.Seconds ? MinimumSeconds : 1;

    internal static int MaximumAmount(DurationUnit unit) => MaximumSeconds / SecondsPerUnit(unit);

    internal static int LimitSeconds(int seconds) => Math.Clamp(seconds, MinimumSeconds, MaximumSeconds);

    internal static int CountdownLimit(int seconds) => Math.Min(10, LimitSeconds(seconds) - 1);
}

internal sealed class AppSettings
{
    public bool Enabled { get; set; }
    public int IntervalSeconds { get; set; } = SaveInterval.DefaultSeconds;
    public DurationUnit IntervalUnit { get; set; } = DurationUnit.Minutes;
    public int CountdownSeconds { get; set; } = 3;
    public bool ShowFloating { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool WatchRisk { get; set; }
    public List<AppRule> Rules { get; set; } = [];
    public Dictionary<string, string> PreferredPaths { get; set; } = new();
    public Dictionary<string, Dictionary<RuleKind, bool>> ProductRules { get; set; } = new();
    public List<string> ExpandedCategories { get; set; } = ["Office 办公"];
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
    public string? ProductId { get; set; }
    public string ExePath { get; set; } = "";
    public string Name { get; set; } = "";
    public bool AutoSave { get; set; }
    public bool GuardClose { get; set; }
    public bool GuardShutdown { get; set; }

    internal bool IsEnabled(RuleKind kind) => kind switch
    {
        RuleKind.AutoSave => AutoSave,
        RuleKind.GuardClose => GuardClose,
        _ => GuardShutdown
    };

    internal void Set(RuleKind kind, bool enabled)
    {
        switch (kind)
        {
            case RuleKind.AutoSave: AutoSave = enabled; break;
            case RuleKind.GuardClose: GuardClose = enabled; break;
            case RuleKind.GuardShutdown: GuardShutdown = enabled; break;
        }
    }
}

internal static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CtrlSSaveAssistant");
    private static readonly string SettingsPath = Path.Combine(DirectoryPath, "settings.json");
    internal static readonly string LogPath = Path.Combine(DirectoryPath, "activity.log");

    private static string CustomIconPath(string path) => Path.Combine(DirectoryPath, "icons",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))) + ".png");

    internal static void RememberCustomIcon(string path, Bitmap mark)
    {
        try
        {
            string file = CustomIconPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            mark.Save(file + ".tmp", System.Drawing.Imaging.ImageFormat.Png);
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException) { }
    }

    internal static Bitmap? ReadCustomIcon(string? path)
    {
        if (path is null) return null;
        try
        {
            string file = CustomIconPath(path);
            if (!File.Exists(file)) return null;
            using var image = new Bitmap(file);
            return new Bitmap(image);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException)
        {
            return null;
        }
    }

    internal static AppSettings Load()
    {
        if (!File.Exists(SettingsPath))
            return new AppSettings();

        using var document = JsonDocument.Parse(File.ReadAllText(SettingsPath));
        var stored = document.RootElement;
        var settings = stored.Deserialize<AppSettings>(JsonOptions)
            ?? throw new InvalidDataException("设置文件内容为空。");
        if (!stored.TryGetProperty(nameof(AppSettings.IntervalSeconds), out _) &&
            stored.TryGetProperty("IntervalMinutes", out var minutes) &&
            minutes.ValueKind == JsonValueKind.Number && minutes.TryGetInt32(out int oldAmount))
        {
            settings.IntervalUnit = DurationUnit.Minutes;
            settings.IntervalSeconds = Math.Clamp(oldAmount, 1, SaveInterval.MaximumAmount(DurationUnit.Minutes)) * 60;
        }
        settings.IntervalSeconds = SaveInterval.LimitSeconds(settings.IntervalSeconds);
        if (!Enum.IsDefined(settings.IntervalUnit) ||
            settings.IntervalSeconds % SaveInterval.SecondsPerUnit(settings.IntervalUnit) != 0)
            settings.IntervalUnit = DurationUnit.Seconds;
        settings.CountdownSeconds = Math.Clamp(settings.CountdownSeconds, 0, SaveInterval.CountdownLimit(settings.IntervalSeconds));
        settings.FloatingWidth = Math.Clamp(settings.FloatingWidth, 36, 240);
        settings.FloatingOpacity = Math.Clamp(settings.FloatingOpacity, 50, 100);
        if (!Enum.IsDefined(settings.FloatingDock))
            settings.FloatingDock = DockEdge.None;
        settings.Rules = (settings.Rules ?? []).Where(rule =>
                rule is not null && !string.IsNullOrWhiteSpace(rule.ExePath) &&
                Path.IsPathFullyQualified(rule.ExePath))
            .DistinctBy(rule => rule.ExePath, StringComparer.OrdinalIgnoreCase).ToList();
        settings.PreferredPaths ??= new();
        settings.ProductRules ??= new();
        settings.ExpandedCategories ??= ["Office 办公"];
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
