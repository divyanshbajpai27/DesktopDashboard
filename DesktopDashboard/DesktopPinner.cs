using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace DesktopDashboard;

/// <summary>
/// Pins the dashboard to the desktop layer (behind normal windows, survives Win+D) WITHOUT
/// ever covering the taskbar.
///
/// Why the taskbar used to disappear:
///  1. The window was sized to the whole monitor. A borderless window that covers an entire monitor
///     and gets activated is treated by Explorer as a "fullscreen app", so it hides the taskbar -
///     and it did so again every time you clicked the dashboard.
///  2. When started at logon, the app raced explorer.exe: the taskbar / desktop did not exist yet,
///     so the window was pinned to nothing and sized before the work area was known.
///  3. SetWindowPos was fed WPF device-independent units instead of pixels.
///
/// Now: we wait for the shell, size to the monitor WORK AREA in real pixels, stay 1px short if the
/// work area equals the monitor (auto-hide taskbar), and re-fit whenever the taskbar / display /
/// work area changes or Explorer restarts.
/// </summary>
public static class DesktopPinner
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowEx(IntPtr parentHandle, IntPtr childAfter, string className, string? windowTitle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private const int GWL_EXSTYLE = -20;
    private const int GWLP_HWNDPARENT = -8;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_HIDEWINDOW = 0x0080;
    private const uint MONITOR_DEFAULTTOPRIMARY = 1;

    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_MINIMIZE = 0xF020;
    private const int SPI_SETWORKAREA = 0x002F;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int left; public int top; public int right; public int bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    private static bool _hooked;
    private static uint _taskbarCreatedMsg;

    // ------------------------------------------------------------------ startup helpers

    /// <summary>
    /// Waits until Explorer has created the taskbar AND the desktop icon view.
    /// Needed when the app is launched at logon, before the shell is fully up.
    /// </summary>
    public static async Task WaitForShellAsync(int timeoutSeconds = 120)
    {
        var started = DateTime.UtcNow;
        while ((DateTime.UtcNow - started).TotalSeconds < timeoutSeconds)
        {
            if (IsShellReady())
            {
                // Let the taskbar finish populating tray / pinned icons before we appear.
                await Task.Delay(1500);
                Log($"Shell ready after {(DateTime.UtcNow - started).TotalSeconds:0.0}s");
                return;
            }
            await Task.Delay(500);
        }
        Log($"Shell NOT ready after {timeoutSeconds}s - continuing anyway");
    }

    private static bool IsShellReady()
    {
        return FindWindow("Shell_TrayWnd", null) != IntPtr.Zero
            && TryFindShellView() != IntPtr.Zero;
    }

    public static void Log(string message)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopDashboard");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "startup.log");
            if (File.Exists(file) && new FileInfo(file).Length > 200_000) File.Delete(file);
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
        }
        catch
        {
            // logging must never crash the dashboard
        }
    }

    // ------------------------------------------------------------------ pinning

    public static void PinToDesktop(Window window)
    {
        IntPtr windowHandle = new WindowInteropHelper(window).Handle;
        if (windowHandle == IntPtr.Zero) return;

        // 1. Hide from Alt + Tab switcher
        int exStyle = GetWindowLong(windowHandle, GWL_EXSTYLE);
        SetWindowLong(windowHandle, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW);

        // 2. Own the window by the desktop icon view so Win+D brings it along instead of hiding it
        // 3. Fit to the work area (never the full monitor) and sit behind normal apps
        Reattach(windowHandle);

        // 4. Message hook: block minimize / hide, keep bottom z-order, re-fit when the shell changes
        if (!_hooked)
        {
            _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
            HwndSource? source = HwndSource.FromHwnd(windowHandle);
            if (source != null)
            {
                source.AddHook(WndProc);
                _hooked = true;
            }
        }
    }

    private static void Reattach(IntPtr windowHandle)
    {
        IntPtr shellView = TryFindShellView();
        if (shellView != IntPtr.Zero)
        {
            SetWindowLongPtr64(windowHandle, GWLP_HWNDPARENT, shellView);
        }
        FitToWorkArea(windowHandle);
    }

    private static void FitToWorkArea(IntPtr windowHandle)
    {
        IntPtr monitor = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return;

        RECT work = info.rcWork;
        RECT full = info.rcMonitor;

        // Auto-hide taskbar => work area == monitor. A window covering the whole monitor counts as
        // fullscreen and hides the taskbar, so stay 1px short at the bottom.
        if (work.left == full.left && work.top == full.top && work.right == full.right && work.bottom == full.bottom)
        {
            work.bottom -= 1;
        }

        SetWindowPos(windowHandle, HWND_BOTTOM,
            work.left, work.top, work.right - work.left, work.bottom - work.top, SWP_NOACTIVATE);
        Log($"Fit to work area {work.left},{work.top} {work.right - work.left}x{work.bottom - work.top} (monitor {full.right - full.left}x{full.bottom - full.top})");
    }

    private static IntPtr TryFindShellView()
    {
        IntPtr progman = FindWindow("Progman", null);
        IntPtr shellView = progman != IntPtr.Zero
            ? FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null)
            : IntPtr.Zero;

        if (shellView == IntPtr.Zero)
        {
            // Windows 10/11 can host the icon view under a WorkerW window instead of Progman
            EnumWindows((toplevel, param) =>
            {
                IntPtr shell = FindWindowEx(toplevel, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (shell != IntPtr.Zero)
                {
                    shellView = shell;
                    return false; // stop enumerating
                }
                return true;
            }, IntPtr.Zero);
        }

        return shellView;
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Block explicit minimize commands (Win + M)
        if (msg == WM_SYSCOMMAND && ((int)wParam & 0xFFF0) == SC_MINIMIZE)
        {
            handled = true;
            return IntPtr.Zero;
        }

        // Intercept Z-order and visibility changes (Win + D)
        if (msg == WM_WINDOWPOSCHANGING)
        {
            WINDOWPOS pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            pos.flags &= ~SWP_HIDEWINDOW;
            pos.hwndInsertAfter = HWND_BOTTOM;
            Marshal.StructureToPtr(pos, lParam, true);
        }

        // Taskbar moved / resized / auto-hide toggled, resolution changed, or Explorer restarted:
        // re-fit and re-attach so we never end up covering the taskbar.
        bool shellChanged =
            msg == WM_DISPLAYCHANGE ||
            (msg == WM_SETTINGCHANGE && (int)wParam == SPI_SETWORKAREA) ||
            (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg);

        if (shellChanged)
        {
            IntPtr handle = hwnd;
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => Reattach(handle)));
        }

        return IntPtr.Zero;
    }
}
