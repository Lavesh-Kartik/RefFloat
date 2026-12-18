using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using RefFloat.Services;

namespace RefFloat;

public sealed class LockBadgeWindow : Window
{
    private readonly Border _badge;

    public LockBadgeWindow(Action onUnlock)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = 28;
        Height = 28;
        Cursor = Cursors.Hand;
        ToolTip = "Click to Unlock (Ctrl+Alt+T)";

        var icon = new Path
        {
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Stroke = new SolidColorBrush(Color.FromRgb(0xD4, 0xD4, 0xD8)),
            StrokeThickness = 1.6,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse("M7,11 V7 A5,5 0 0 1 17,7 V11 M5,11 H19 C19.6,11 20,11.4 20,12 V19 C20,20.1 19.1,21 18,21 H6 C4.9,21 4,20.1 4,19 V12 C4,11.4 4.4,11 5,11 Z")
        };

        _badge = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(8),
            Opacity = 0.50,
            Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x1A, 0x1A, 0x1E)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x42)),
            BorderThickness = new Thickness(1),
            Child = icon
        };

        Content = _badge;

        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            Win32Helper.EnsureTopmost(hwnd, true);
        };

        MouseEnter += (_, _) => _badge.BeginAnimation(OpacityProperty, new DoubleAnimation(0.95, TimeSpan.FromMilliseconds(120)));
        MouseLeave += (_, _) => _badge.BeginAnimation(OpacityProperty, new DoubleAnimation(0.50, TimeSpan.FromMilliseconds(140)));
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onUnlock();
        };
    }

    public void ShowWithFade()
    {
        if (!IsVisible)
        {
            Show();
        }

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Win32Helper.EnsureTopmost(hwnd, true);
        _badge.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 0.50, TimeSpan.FromMilliseconds(160)));
    }
}
