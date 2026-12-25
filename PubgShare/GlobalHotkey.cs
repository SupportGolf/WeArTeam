using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PubgShare;

internal sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;

    private readonly Window _window;
    private readonly int _id;
    private readonly uint _virtualKey;
    private HwndSource? _source;
    private bool _registered;

    public GlobalHotkey(Window window, uint virtualKey, int id)
    {
        _window = window;
        _virtualKey = virtualKey;
        _id = id;
    }

    public event Action? Pressed;

    public bool Register()
    {
        var helper = new WindowInteropHelper(_window);
        helper.EnsureHandle();
        _source = HwndSource.FromHwnd(helper.Handle);
        _source?.AddHook(WndProc);
        _registered = RegisterHotKey(helper.Handle, _id, ModControl | ModShift, _virtualKey);
        return _registered;
    }

    public void Dispose()
    {
        if (_registered)
        {
            var handle = new WindowInteropHelper(_window).Handle;
            if (handle != IntPtr.Zero)
                UnregisterHotKey(handle, _id);
            _registered = false;
        }

        _source?.RemoveHook(WndProc);
        _source = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == _id)
        {
            Pressed?.Invoke();
            handled = true;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
