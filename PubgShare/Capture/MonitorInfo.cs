using System.Drawing;
using WinForms = System.Windows.Forms;

namespace PubgShare.Capture;

public sealed class MonitorInfo
{
    public required string DeviceName { get; init; }
    public required string DisplayName { get; init; }
    public required Rectangle Bounds { get; init; }
    public required bool IsPrimary { get; init; }

    public override string ToString() => DisplayName;

    public static IReadOnlyList<MonitorInfo> Enumerate()
    {
        var screens = WinForms.Screen.AllScreens;
        var list = new List<MonitorInfo>(screens.Length);
        for (var i = 0; i < screens.Length; i++)
        {
            var screen = screens[i];
            var role = screen.Primary ? "주 모니터" : "보조 모니터";
            list.Add(new MonitorInfo
            {
                DeviceName = screen.DeviceName,
                DisplayName = $"모니터 {i + 1} · {screen.Bounds.Width}x{screen.Bounds.Height} · {role}",
                Bounds = screen.Bounds,
                IsPrimary = screen.Primary
            });
        }
        return list;
    }
}
