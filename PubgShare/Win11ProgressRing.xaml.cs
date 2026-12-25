using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace PubgShare;

public partial class Win11ProgressRing : UserControl
{
    private readonly Storyboard _spin = new();

    public Win11ProgressRing()
    {
        InitializeComponent();
        var animation = new DoubleAnimation
        {
            From = 0,
            To = 360,
            Duration = TimeSpan.FromSeconds(1.05),
            RepeatBehavior = RepeatBehavior.Forever
        };
        Storyboard.SetTarget(animation, SpinTransform);
        Storyboard.SetTargetProperty(animation, new PropertyPath(System.Windows.Media.RotateTransform.AngleProperty));
        _spin.Children.Add(animation);

        Loaded += (_, _) => UpdateSpin();
        Unloaded += (_, _) => _spin.Stop();
        IsVisibleChanged += (_, _) => UpdateSpin();
    }

    private void UpdateSpin()
    {
        if (IsVisible && IsLoaded)
            _spin.Begin(this, true);
        else
            _spin.Stop(this);
    }
}
