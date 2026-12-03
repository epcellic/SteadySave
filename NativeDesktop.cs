using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CtrlSSaveAssistant;

internal sealed record ProcessEntry(string Name, string? ExePath, int Pid);

internal static class ProcessCatalog
{
    private static readonly uint CurrentSessionId = ProcessIdToSessionId(Environment.ProcessId, out uint session)
        ? session : uint.MaxValue;

    internal static bool InCurrentSession(int pid) => CurrentSessionId != uint.MaxValue &&
        ProcessIdToSessionId(pid, out uint session) && session == CurrentSessionId;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(int processId, out uint sessionId);

    private const uint QueryLimitedInformation = 0x1000;
    private const int InsufficientBuffer = 122;

    internal static IReadOnlyList<ProcessEntry> ScanNamed(IEnumerable<string> images)
    {
        var names = images.Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0)
            return [];
        return ScanMatching(names.Contains);
    }

    internal static IReadOnlyList<ProcessEntry> ScanMatching(Func<string, bool> matches)
    {
        var found = new List<ProcessEntry>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId && matches(process.ProcessName) && InCurrentSession(process.Id))
                        found.Add(ReadEntry(process));
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception)
                {
                    // A process can disappear during enumeration.
                }
            }
        }
        return found;
    }

    internal static IReadOnlyList<ProcessEntry> ScanPaths(IEnumerable<string> paths)
    {
        var expected = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ScanNamed(expected)
            .Where(entry => entry.ExePath is { } path && expected.Contains(path)).ToList();
    }

    internal static ProcessEntry? Find(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return ReadEntry(process);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static ProcessEntry ReadEntry(Process process)
    {
        int pid = process.Id;
        using SafeProcessHandle handle = OpenForQuery(pid);
        string? path = ReadImagePath(handle);
        if (path is not null)
            return new ProcessEntry(Path.GetFileName(path), path, pid);

        try
        {
            return new ProcessEntry(process.ProcessName, null, pid);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            return new ProcessEntry($"PID {pid}", null, pid);
        }
    }

    private static string? ReadImagePath(SafeProcessHandle handle)
    {
        if (handle.IsInvalid)
            return null;

        var path = new StringBuilder(512);
        int size = path.Capacity;
        if (QueryFullProcessImageName(handle, 0, path, ref size))
            return path.ToString();
        if (Marshal.GetLastWin32Error() != InsufficientBuffer)
            return null;

        size = 32768;
        path.EnsureCapacity(size);
        return QueryFullProcessImageName(handle, 0, path, ref size) ? path.ToString() : null;
    }

    internal static SafeProcessHandle OpenForQuery(int pid) => OpenProcess(QueryLimitedInformation, false, pid);

    internal static SafeProcessHandle OpenForLifetime(int pid)
    {
        const uint Synchronize = 0x00100000;
        return OpenProcess(Synchronize, false, pid);
    }

    internal static bool IsRunning(SafeProcessHandle process)
    {
        const uint WaitTimeout = 258;
        return WaitForSingleObject(process, 0) == WaitTimeout;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int size);
}

internal static class NativeDesktop
{
    private const uint GetRoot = 2;
    private const uint GetOwner = 4;
    private const int RestoreWindow = 9;
    private const uint CloseWindowMessage = 0x0010;
    private const uint GuiMenuOrMove = 0x001E;
    private const uint DesktopReadObjects = 0x0001;
    private const int UserObjectName = 2;
    private const int CurrentSession = -1;
    private const int SessionConnectState = 8;
    private const int ActiveSession = 0;
    private const ushort ShiftKey = 0x10;
    private const ushort ControlKey = 0x11;
    private const ushort AltKey = 0x12;
    private const ushort SaveKey = 0x53;
    private const ushort LeftWindowsKey = 0x5B;
    private const ushort RightWindowsKey = 0x5C;
    private const uint KeyboardInput = 1;
    private const uint KeyUp = 0x0002;
    private const uint TokenQuery = 0x0008;
    private const int TokenIntegrityLevel = 25;
    private static readonly int InputSize = Marshal.SizeOf<Input>();
    private static readonly Lazy<int?> OwnIntegrity = new(() => ReadIntegrityLevel(Environment.ProcessId));

    internal static nint Foreground => GetForegroundWindow();

    internal static int OwnerPid(nint window)
    {
        if (window == 0 || GetWindowThreadProcessId(window, out int pid) == 0)
            return 0;

        return pid;
    }

    internal static bool IsUsableWindow(nint window) =>
        IsTopLevelProgramWindow(window) && IsWindowEnabled(window) && !IsHungAppWindow(window);

    internal static bool ReadyForCountdown(nint window, int pid) =>
        Foreground == window && OwnerPid(window) == pid && IsInteractiveDesktop() &&
        HasTargetFocus(window, pid);

    private static bool IsTopLevelProgramWindow(nint window) =>
        window != 0 && IsWindow(window) && IsWindowVisible(window) && window != GetShellWindow() &&
        GetAncestor(window, GetRoot) == window && GetWindow(window, GetOwner) == 0;

    internal static bool Activate(nint window)
    {
        if (!IsInteractiveDesktop() || !IsUsableWindow(window))
            return false;

        if (IsIconic(window))
            ShowWindowAsync(window, RestoreWindow);
        if (Foreground != window)
            SetForegroundWindow(window);

        return Foreground == window;
    }

    internal static nint SaveDialogFor(nint owner, int pid)
    {
        if (OwnerPid(owner) != pid || !IsWindowVisible(owner))
            return 0;
        nint popup = GetLastActivePopup(owner);
        if (popup == 0 || popup == owner || OwnerPid(popup) != pid || !IsWindowVisible(popup) ||
            !IsWindowEnabled(popup) || IsHungAppWindow(popup))
            return 0;

        if (!IsWindowEnabled(owner))
            return popup;
        var className = new StringBuilder(32);
        return GetClassName(popup, className, className.Capacity) > 0 &&
            className.ToString() == "#32770" && Foreground == popup ? popup : 0;
    }

    internal static void BringSaveDialogForward(nint owner, int pid)
    {
        if (IsInteractiveDesktop() && SaveDialogFor(owner, pid) is var popup && popup != 0)
            SetForegroundWindow(popup);
    }

    internal static bool TrySendSave(nint window, out string notice)
    {
        if (!IsInteractiveDesktop())
        {
            notice = "已跳过，当前桌面已锁定或不可操作";
            return false;
        }

        int pid = OwnerPid(window);
        if (pid == 0 || pid == Environment.ProcessId || Foreground != window || !IsUsableWindow(window) || IsIconic(window))
        {
            notice = "已跳过，目标窗口未处于可操作的前台状态";
            return false;
        }

        int? targetIntegrity = ReadIntegrityLevel(pid);
        if (OwnIntegrity.Value is not int ownLevel || targetIntegrity is not int targetLevel || targetLevel > ownLevel)
        {
            notice = "已跳过，目标窗口权限较高或无法核验";
            return false;
        }

        Input[] input =
        {
            Keystroke(ControlKey, 0),
            Keystroke(SaveKey, 0),
            Keystroke(SaveKey, KeyUp),
            Keystroke(ControlKey, KeyUp),
        };

        if (IsKeyDown(ControlKey) || IsKeyDown(ShiftKey) || IsKeyDown(AltKey) ||
            IsKeyDown(LeftWindowsKey) || IsKeyDown(RightWindowsKey) || IsKeyDown(SaveKey))
        {
            notice = "已跳过，有修饰键或 S 键正被按下";
            return false;
        }

        if (!HasTargetFocus(window, pid))
        {
            notice = "已跳过，目标窗口焦点已变化或有菜单或对话框打开";
            return false;
        }

        if (Foreground != window || OwnerPid(window) != pid)
        {
            notice = "已跳过，发送前目标窗口已变化";
            return false;
        }

        uint sent = SendInput((uint)input.Length, input, InputSize);
        if (sent == input.Length)
        {
            notice = "已发送 Ctrl+S";
            return true;
        }

        if (sent != 0)
        {
            // Release any injected keys if Windows accepted only part of the batch.
            Input[] releases = sent == 2 ? new[] { input[2], input[3] } : new[] { input[3] };
            SendInput((uint)releases.Length, releases, InputSize);
        }

        notice = "发送失败，Windows 未接收完整的 Ctrl+S";
        return false;
    }

    internal static bool TryCloseNormally(nint window, int expectedPid) =>
        expectedPid > 0 && expectedPid != Environment.ProcessId && IsInteractiveDesktop() &&
        IsUsableWindow(window) && OwnerPid(window) == expectedPid && PostMessage(window, CloseWindowMessage, 0, 0);

    internal static IReadOnlyList<nint> WindowsFor(int pid, bool includeUnavailable = false)
    {
        var windows = new List<nint>();
        if (pid > 0)
        {
            EnumWindows((window, _) =>
            {
                if (OwnerPid(window) == pid &&
                    (includeUnavailable ? IsTopLevelProgramWindow(window) : IsUsableWindow(window)))
                    windows.Add(window);

                return true;
            }, 0);
        }

        return windows;
    }

    private static bool HasTargetFocus(nint window, int pid)
    {
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        var className = new StringBuilder(128);
        return GetGUIThreadInfo(0, ref info) && info.Active == window && (info.Flags & GuiMenuOrMove) == 0 &&
            info.Focus != 0 && GetAncestor(info.Focus, GetRoot) == window && OwnerPid(info.Focus) == pid &&
            GetClassName(window, className, className.Capacity) > 0 && className.ToString() != "#32770";
    }

    private static bool IsInteractiveDesktop()
    {
        if (!WTSQuerySessionInformation(0, CurrentSession, SessionConnectState, out nint state, out int bytes))
            return false;

        try
        {
            if (state == 0 || bytes < sizeof(int) || Marshal.ReadInt32(state) != ActiveSession)
                return false;
        }
        finally
        {
            if (state != 0)
                WTSFreeMemory(state);
        }

        nint inputDesktop = OpenInputDesktop(0, false, DesktopReadObjects);
        if (inputDesktop == 0)
            return false;

        try
        {
            nint threadDesktop = GetThreadDesktop(GetCurrentThreadId());
            string? inputName = DesktopName(inputDesktop);
            return inputName is not null && string.Equals(inputName, DesktopName(threadDesktop), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseDesktop(inputDesktop);
        }
    }

    private static string? DesktopName(nint desktop)
    {
        var name = new StringBuilder(256);
        return desktop != 0 && GetUserObjectInformation(desktop, UserObjectName, name, name.Capacity * sizeof(char), out _)
            ? name.ToString() : null;
    }

    private static int? ReadIntegrityLevel(int pid)
    {
        using SafeProcessHandle process = ProcessCatalog.OpenForQuery(pid);
        if (process.IsInvalid || !OpenProcessToken(process, TokenQuery, out SafeAccessTokenHandle token))
            return null;

        using (token)
        {
            GetTokenInformation(token, TokenIntegrityLevel, 0, 0, out int length);
            if (length <= 0 || length > 4096)
                return null;

            nint buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, length, out _))
                    return null;

                nint sid = Marshal.ReadIntPtr(buffer);
                if (sid == 0)
                    return null;

                nint countAddress = GetSidSubAuthorityCount(sid);
                byte count = countAddress == 0 ? (byte)0 : Marshal.ReadByte(countAddress);
                nint authority = count == 0 ? 0 : GetSidSubAuthority(sid, (uint)(count - 1));
                return authority == 0 ? null : Marshal.ReadInt32(authority);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    private static bool IsKeyDown(ushort key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private static Input Keystroke(ushort key, uint flags) => new()
    {
        Type = KeyboardInput,
        Data = new InputData { Keyboard = new KeyboardEvent { VirtualKey = key, Flags = flags } },
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardEvent Keyboard;
        [FieldOffset(0)] public MouseEvent Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardEvent
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    // The native INPUT union must match the size and alignment of its largest member.
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseEvent
    {
        public int X;
        public int Y;
        public uint Data;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size;
        public uint Flags;
        public nint Active;
        public nint Focus;
        public nint Capture;
        public nint MenuOwner;
        public nint MoveSize;
        public nint Caret;
        public int CaretLeft;
        public int CaretTop;
        public int CaretRight;
        public int CaretBottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern bool ShutdownBlockReasonCreate(nint window, string reason);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool ShutdownBlockReasonDestroy(nint window);

    private delegate bool EnumWindowCallback(nint window, nint parameter);

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int processId);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern nint GetLastActivePopup(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true, SetLastError = true)]
    private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int virtualKey);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetUserObjectInformation(nint handle, int index, StringBuilder name, int length, out int needed);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", ExactSpelling = true)]
    private static extern bool WTSQuerySessionInformation(nint server, int session, int infoClass, out nint buffer, out int bytes);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(nint memory);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass, nint buffer, int length, out int needed);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthorityCount(nint sid);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthority(nint sid, uint index);
}
