using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.CSharp.RuntimeBinder;
using Microsoft.Win32;

namespace CtrlSSaveAssistant;

internal sealed record IndustryApp(string Name, string Category, string ExePath, bool OnDisk, string? ProductId);

internal static class IndustryCatalog
{
    private static readonly HashSet<string> SystemImages = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "FileExplorer.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
        "SearchHost.exe", "SearchApp.exe", "SearchUI.exe", "ApplicationFrameHost.exe", "SystemSettings.exe",
        "Taskmgr.exe", "dwm.exe", "sihost.exe", "svchost.exe", "RuntimeBroker.exe"
    };

    internal static bool IsSystemProgram(string path) => SystemImages.Contains(Path.GetFileName(path));

    private static readonly string[] VendorFolders =
    [
        "Autodesk", "Siemens", "Siemens PLM Software", "Rockwell Software", "Rockwell Automation",
        "Beckhoff", "CODESYS", "MELSOFT", "OMRON", "National Instruments", "SOLIDWORKS Corp",
        "Dassault Systemes", "PTC", "Robert McNeel & Associates", "Trimble", "SketchUp",
        "ANSYS Inc", "COMSOL", "MATLAB", "EPLAN", "Altium", "KiCad", "LTC", "ArcGIS", "ESRI",
        "Adobe", "Blackmagic Design", "Blender Foundation", "Maxon", "REAPER (x64)", "Avid",
        "Audacity", "RStudio", "OriginLab", "Microsoft Power BI Desktop", "Tableau", "IBM",
        "Microsoft Office", "Kingsoft", "WPS Office", "ONLYOFFICE", "CAXA", "ZWSOFT", "Graphisoft",
        "Steinberg", "Corel", "LINDO Systems", "Blue Marble Geo", "Maple", "Wolfram Research"
    ];

    private static readonly EnumerationOptions FilesHere = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    internal static string? ProductName(string path) => MatchImage(path)?.Name;

    internal static IReadOnlyList<IndustryApp> Scan(CancellationToken stop)
    {
        var items = new Dictionary<string, IndustryApp>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var installedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddKnown(string? candidate, string? evidence = null)
        {
            string? path = LocalExecutable(candidate);
            if (path is null || items.ContainsKey(path) || MatchImage(path, evidence) is not { } product ||
                !File.Exists(path))
                return;
            items[path] = new IndustryApp(product.Name, product.Category, path, OnDisk: true, product.Id);
        }

        // Registry values and shortcuts are read as data. No discovered command is launched.
        foreach (var (hive, view) in RegistrySources())
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var applications = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
                if (applications is not null)
                {
                    foreach (string name in applications.GetSubKeyNames())
                    {
                        if (ProductLibrary.ByImage(name) is null)
                            continue;
                        using var key = applications.OpenSubKey(name);
                        AddKnown(key?.GetValue(null) as string);
                    }
                }

                using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall is null)
                    continue;
                foreach (string keyName in uninstall.GetSubKeyNames())
                {
                    stop.ThrowIfCancellationRequested();
                    using var key = uninstall.OpenSubKey(keyName);
                    if (key?.GetValue("DisplayName") is not string title || !IsProductLabel(title))
                        continue;
                    AddKnown(key.GetValue("DisplayIcon") as string, title);
                    if (LocalDirectory(key.GetValue("InstallLocation") as string) is { } folder)
                        installedRoots.Add(folder);
                }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or SecurityException)
            {
                // The other views and discovery sources remain available.
            }
        }

        ReadShortcuts((candidate, title) =>
        {
            AddKnown(candidate, title);
            // Products without a stable image name need an explicitly named editor shortcut.
            if (title is null || LocalExecutable(candidate) is not { } path || items.ContainsKey(path) ||
                !File.Exists(path) || IsSystemProgram(path))
                return;
            var named = ProductLibrary.All.FirstOrDefault(product => product.Images.Length == 0 &&
                (title.Equals(product.Name, StringComparison.OrdinalIgnoreCase) ||
                 title.StartsWith(product.Name + " ", StringComparison.OrdinalIgnoreCase)));
            if (named is not null)
                items[path] = new(named.Name, named.Category, path, true, named.Id);
        }, stop);
        foreach (var process in ProcessCatalog.ScanMatching(name => ProductLibrary.ByImage(name + ".exe") is not null))
            AddKnown(process.ExePath);

        string localApps = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (LocalDirectory(Path.Combine(localApps, "Kingsoft")) is { } kingsoft)
            installedRoots.Add(kingsoft);
        foreach (string location in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Path.Combine(localApps, "Programs") })
        {
            if (LocalDirectory(location) is not { } root)
                continue;
            var subfolders = Items(root, "*", directories: true);
            foreach (string folder in subfolders)
            {
                string name = Path.GetFileName(folder);
                if (VendorFolders.Contains(name, StringComparer.OrdinalIgnoreCase) || IsProductLabel(name))
                    installedRoots.Add(folder);
            }
        }

        ScanInstallDirectories(installedRoots, folders, AddKnown, stop);

        return items.Values.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.ExePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void ScanInstallDirectories(IEnumerable<string> roots, HashSet<string> folders,
        Action<string?, string?> add, CancellationToken stop)
    {
        foreach (string root in roots.OrderByDescending(path => path.Length))
        {
            var pending = new Queue<(string Path, int Depth)>();
            pending.Enqueue((root, 0));
            int visited = 0;
            while (pending.Count > 0 && visited < 460 && folders.Count < 5_000)
            {
                stop.ThrowIfCancellationRequested();
                var (directory, depth) = pending.Dequeue();
                if (!folders.Add(directory))
                    continue;
                visited++;
                foreach (string file in Items(directory, "*.exe", directories: false))
                    add(file, null);
                if (depth < 5)
                {
                    foreach (string subfolder in Items(directory, "*", directories: true))
                        pending.Enqueue((subfolder, depth + 1));
                }
            }
        }

    }

    private static IEnumerable<(RegistryHive Hive, RegistryView View)> RegistrySources()
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            yield return (hive, RegistryView.Registry64);
            if (Environment.Is64BitOperatingSystem)
                yield return (hive, RegistryView.Registry32);
        }
    }

    internal static CatalogProduct? MatchImage(string path, string? evidence = null)
    {
        string image = Path.GetFileName(path);
        var product = ProductLibrary.ByImage(image);
        if (product is null)
            return null;
        if (image.Equals("et.exe", StringComparison.OrdinalIgnoreCase) &&
            !new[] { "Kingsoft", "WPS", "金山" }.Any(token => path.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                evidence?.Contains(token, StringComparison.OrdinalIgnoreCase) == true))
            return null;
        if (product.Hints.Length == 0 || product.Hints.Any(hint =>
            path.Contains(hint, StringComparison.OrdinalIgnoreCase) ||
            evidence?.Contains(hint, StringComparison.OrdinalIgnoreCase) == true))
            return product;
        return null;
    }

    private static bool IsProductLabel(string name) => ProductLibrary.All.Any(product =>
        name.Contains(product.Name, StringComparison.OrdinalIgnoreCase) || product.Aliases.Any(alias =>
            alias.Length >= 5 && name.Contains(alias, StringComparison.OrdinalIgnoreCase)));

    private static string? LocalExecutable(string? value)
    {
        string expanded = Environment.ExpandEnvironmentVariables(value ?? "").Trim().TrimStart('"');
        int extension = expanded.LastIndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (extension < 0)
            return null;
        return LocalPath(expanded[..(extension + 4)]);
    }

    private static string? LocalDirectory(string? value)
    {
        string? path = LocalPath(Environment.ExpandEnvironmentVariables(value ?? "").Trim().Trim('"'));
        if (path is null || path == Path.GetPathRoot(path) || !Directory.Exists(path))
            return null;
        return Path.TrimEndingDirectorySeparator(path);
    }

    private static string? LocalPath(string value)
    {
        if (!Path.IsPathFullyQualified(value) || value.StartsWith(@"\\", StringComparison.Ordinal))
            return null;
        try
        {
            return Path.GetFullPath(value);
        }
        catch (Exception failure) when (failure is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string[] Items(string directory, string pattern, bool directories)
    {
        try
        {
            return directories
                ? Directory.GetDirectories(directory, pattern, FilesHere)
                : Directory.GetFiles(directory, pattern, FilesHere);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void ReadShortcuts(Action<string?, string?> add, CancellationToken stop)
    {
        var shortcutRoots = new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms };
        object? shell = null;
        try
        {
            if (Type.GetTypeFromProgID("WScript.Shell") is not { } type)
                return;
            shell = Activator.CreateInstance(type);
            if (shell is null)
                return;

            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
                MaxRecursionDepth = 6,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var root in shortcutRoots)
            {
                if (LocalDirectory(Environment.GetFolderPath(root)) is not { } folder)
                    continue;
                foreach (string file in Directory.EnumerateFiles(folder, "*.lnk", options))
                {
                    stop.ThrowIfCancellationRequested();
                    string title = Path.GetFileNameWithoutExtension(file);
                    object? link = null;
                    try
                    {
                        link = ((dynamic)shell).CreateShortcut(file);
                        string? target = ((dynamic)link).TargetPath;
                        add(target, title);
                    }
                    catch (Exception failure) when (failure is COMException or RuntimeBinderException)
                    {
                        // A shortcut may point to a non-file shell item.
                    }
                    finally
                    {
                        if (link is not null && Marshal.IsComObject(link))
                            Marshal.FinalReleaseComObject(link);
                    }
                }
            }
        }
        catch (Exception failure) when (failure is COMException or IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            if (shell is not null && Marshal.IsComObject(shell))
                Marshal.FinalReleaseComObject(shell);
        }
    }
}
