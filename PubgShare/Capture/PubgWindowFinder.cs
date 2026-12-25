using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace PubgShare.Capture;

internal enum PubgBroadcastState
{
    NotRunning,
    RunningWithoutWindow,
    Minimized,
    Ready
}

internal readonly record struct PubgBroadcastStatus(PubgBroadcastState State, string Message, bool CanBroadcast);

internal static class PubgWindowFinder
{
    public static PubgBroadcastStatus GetBroadcastStatus()
    {
        var processRunning = IsGameProcessRunning();
        var hwnd = FindGameWindow();

        if (hwnd == IntPtr.Zero)
        {
            return processRunning
                ? new PubgBroadcastStatus(PubgBroadcastState.RunningWithoutWindow, "PUBG 실행 중 · 게임 창을 아직 찾지 못했습니다.", false)
                : new PubgBroadcastStatus(PubgBroadcastState.NotRunning, "PUBG를 찾지 못했습니다 · 게임을 실행하면 송출할 수 있습니다.", false);
        }

        if (IsIconic(hwnd))
            return new PubgBroadcastStatus(PubgBroadcastState.Minimized, "PUBG 감지됨 · 창이 최소화되어 송출할 수 없습니다.", false);

        if (!TryGetGameBounds(out _))
            return new PubgBroadcastStatus(PubgBroadcastState.RunningWithoutWindow, "PUBG 감지됨 · 게임 화면을 아직 읽을 수 없습니다.", false);

        return new PubgBroadcastStatus(PubgBroadcastState.Ready, "PUBG 감지됨 · 게임 화면 송출 가능", true);
    }

    public static bool TryGetGameWindow(out IntPtr hwnd)
    {
        hwnd = FindGameWindow();
        return hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && !IsIconic(hwnd);
    }

    public static bool TryGetGameBounds(out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (!TryGetGameWindow(out var hwnd))
            return false;

        if (!GetClientRect(hwnd, out var client) || client.Right <= client.Left || client.Bottom <= client.Top)
            return false;

        var origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin))
            return false;

        bounds = new Rectangle(origin.X, origin.Y, client.Right - client.Left, client.Bottom - client.Top);
        return bounds.Width >= 320 && bounds.Height >= 240;
    }

    public static MonitorInfo? FindMonitorForGame(IReadOnlyList<MonitorInfo> monitors, Rectangle gameBounds)
    {
        return monitors
            .Select(monitor => (monitor, area: Rectangle.Intersect(monitor.Bounds, gameBounds)))
            .Where(item => item.area.Width > 0 && item.area.Height > 0)
            .OrderByDescending(item => item.area.Width * item.area.Height)
            .Select(item => item.monitor)
            .FirstOrDefault();
    }

    private static bool IsGameProcessRunning()
    {
        var processes = Process.GetProcessesByName("TslGame");
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    private static IntPtr FindGameWindow()
    {
        foreach (var process in Process.GetProcessesByName("TslGame"))
        {
            try
            {
                if (process.MainWindowHandle != IntPtr.Zero)
                    return process.MainWindowHandle;
            }
            catch
            {
                // Process may exit while enumerating.
            }
            finally
            {
                process.Dispose();
            }
        }

        IntPtr found = IntPtr.Zero;
        var self = Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
                return true;

            GetWindowThreadProcessId(hwnd, out int processId);
            if (processId == self)
                return true;

            var title = GetWindowTitle(hwnd);
            if (title.Contains("BATTLEGROUNDS", StringComparison.OrdinalIgnoreCase) ||
                title.StartsWith("PUBG:", StringComparison.OrdinalIgnoreCase))
            {
                found = hwnd;
                return false;
            }

            return true;
        }, IntPtr.Zero);

        return found;
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var length = GetWindowTextLength(hwnd);
        if (length <= 0)
            return string.Empty;

        var builder = new StringBuilder(length + 1);
        _ = GetWindowText(hwnd, builder, builder.Capacity);
        return builder.ToString();
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }
}
