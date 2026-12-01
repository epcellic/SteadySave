using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.CSharp.RuntimeBinder;
using Microsoft.Win32;

namespace CtrlSSaveAssistant;

internal sealed record AppReference(string ExePath, string Name);
internal sealed record IndustryApp(string Name, string Category, string ExePath, bool OnDisk);

internal static class IndustryCatalog
{
    private sealed record Product(string Name, string Category, string Names, string? PathHint = null)
    {
        public string[] Executables { get; } = Names.Split('|');
    }

    private const string Automation = "工控自动化";
    private const string Design = "工程设计";
    private const string Simulation = "仿真计算";
    private const string Electronics = "电子电气";
    private const string Geospatial = "地理信息";
    private const string Media = "图形影视";
    private const string Audio = "音频制作";
    private const string Analytics = "数据分析";

    private static readonly Product[] Products =
    [
        new("TIA Portal", Automation, "Siemens.Automation.Portal.exe"),
        new("SIMATIC STEP 7", Automation, "s7tgtopx.exe"),
        new("SIMATIC WinCC", Automation, "WinCCExplorer.exe"),
        new("CODESYS", Automation, "CODESYS.exe"),
        new("TwinCAT XAE", Automation, "TcXaeShell.exe"),
        new("Studio 5000 Logix Designer", Automation, "LogixDesigner.exe|RSLogix5000.exe"),
        new("GX Works", Automation, "GXW3.exe|GXW2.exe"),
        new("CX-Programmer", Automation, "CX-P.exe"),
        new("LabVIEW", Automation, "LabVIEW.exe"),
        new("AutoCAD", Design, "acad.exe|acadlt.exe"),
        new("Autodesk Revit", Design, "Revit.exe"),
        new("Autodesk Inventor", Design, "Inventor.exe"),
        new("SOLIDWORKS", Design, "SLDWORKS.exe"),
        new("Siemens NX", Design, "ugraf.exe"),
        new("Solid Edge", Design, "Edge.exe", "Solid Edge"),
        new("PTC Creo", Design, "parametric.exe", "Creo"),
        new("CATIA", Design, "CNEXT.exe"),
        new("FreeCAD", Design, "FreeCAD.exe"),
        new("Rhinoceros", Design, "Rhino.exe"),
        new("SketchUp", Design, "SketchUp.exe"),
        new("Tekla Structures", Design, "TeklaStructures.exe"),
        new("ANSYS Workbench", Simulation, "RunWB2.exe"),
        new("ANSYS SpaceClaim", Simulation, "SpaceClaim.exe"),
        new("COMSOL Multiphysics", Simulation, "comsol.exe"),
        new("MATLAB", Simulation, "MATLAB.exe"),
        new("EPLAN", Electronics, "EPLAN.exe|W3u.exe", "EPLAN"),
        new("Altium Designer", Electronics, "X2.exe|AltiumDesigner.exe", "Altium"),
        new("KiCad", Electronics, "kicad.exe"),
        new("KiCad PCB Editor", Electronics, "pcbnew.exe"),
        new("KiCad Schematic Editor", Electronics, "eeschema.exe"),
        new("LTspice", Electronics, "LTspice.exe|XVIIx64.exe"),
        new("ArcGIS Pro", Geospatial, "ArcGISPro.exe"),
        new("ArcMap", Geospatial, "ArcMap.exe"),
        new("QGIS", Geospatial, "qgis-bin.exe|qgis-ltr-bin.exe"),
        new("Global Mapper", Geospatial, "GlobalMapper.exe"),
        new("Adobe Photoshop", Media, "Photoshop.exe"),
        new("Adobe Illustrator", Media, "Illustrator.exe"),
        new("Adobe InDesign", Media, "InDesign.exe"),
        new("Adobe Premiere Pro", Media, "Adobe Premiere Pro.exe"),
        new("Adobe After Effects", Media, "AfterFX.exe"),
        new("DaVinci Resolve", Media, "Resolve.exe", "DaVinci Resolve"),
        new("Blender", Media, "blender.exe"),
        new("Autodesk 3ds Max", Media, "3dsmax.exe"),
        new("Autodesk Maya", Media, "maya.exe"),
        new("Cinema 4D", Media, "Cinema 4D.exe"),
        new("REAPER", Audio, "reaper.exe"),
        new("Pro Tools", Audio, "ProTools.exe"),
        new("Audacity", Audio, "Audacity.exe"),
        new("RStudio", Analytics, "rstudio.exe"),
        new("Origin", Analytics, "Origin64.exe", "OriginLab"),
        new("Power BI Desktop", Analytics, "PBIDesktop.exe"),
        new("Tableau", Analytics, "tableau.exe"),
        new("IBM SPSS Statistics", Analytics, "stats.exe", "SPSS"),
        new("Stata", Analytics, "StataMP-64.exe|StataSE-64.exe|StataBE-64.exe")
    ];

    private static readonly Dictionary<string, Product> ByImage = Products
        .SelectMany(product => product.Executables.Select(name => (name, product)))
        .ToDictionary(item => item.name, item => item.product, StringComparer.OrdinalIgnoreCase);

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
        "Audacity", "RStudio", "OriginLab", "Microsoft Power BI Desktop", "Tableau", "IBM"
    ];

    private static readonly EnumerationOptions FilesHere = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    internal static string? ProductName(string path) => MatchImage(path)?.Name;

    internal static IReadOnlyList<IndustryApp> Scan(IReadOnlyList<AppReference> configured, CancellationToken stop)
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
            items[path] = new IndustryApp(product.Name, product.Category, path, OnDisk: true);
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
                        if (!ByImage.ContainsKey(name))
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

        ReadShortcuts(AddKnown, stop);
        foreach (var process in ProcessCatalog.ScanNamed(ByImage.Keys))
            AddKnown(process.ExePath);

        foreach (Environment.SpecialFolder rootFolder in new[] {
            Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            if (LocalDirectory(Environment.GetFolderPath(rootFolder)) is not { } root)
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

        foreach (var app in configured)
        {
            if (IsSystemProgram(app.ExePath) || items.ContainsKey(app.ExePath))
                continue;
            var product = MatchImage(app.ExePath);
            string name = product?.Name ?? (string.IsNullOrWhiteSpace(app.Name)
                ? Path.GetFileNameWithoutExtension(app.ExePath) : app.Name);
            items[app.ExePath] = new IndustryApp(name, product?.Category ?? "已添加", app.ExePath,
                LocalExecutable(app.ExePath) is { } path && File.Exists(path));
        }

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
                if (depth < 4)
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

    private static Product? MatchImage(string path, string? evidence = null)
    {
        if (!ByImage.TryGetValue(Path.GetFileName(path), out var product))
            return null;
        var hint = product.PathHint;
        if (hint is null || path.Contains(hint, StringComparison.OrdinalIgnoreCase) ||
            evidence?.Contains(hint, StringComparison.OrdinalIgnoreCase) == true)
            return product;
        return null;
    }

    private static bool IsProductLabel(string name) =>
        Products.Any(product => name.Contains(product.Name, StringComparison.OrdinalIgnoreCase) ||
            (product.PathHint is { Length: > 3 } hint && name.Contains(hint, StringComparison.OrdinalIgnoreCase)));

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
                    if (!IsProductLabel(title))
                        continue;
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
