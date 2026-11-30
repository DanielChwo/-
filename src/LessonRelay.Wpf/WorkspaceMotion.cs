using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LessonRelay.Wpf;

internal static class WorkspaceMotion
{
    internal static ScrollViewer? ScrollViewerFor(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (ScrollViewerFor(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }

    private static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    internal static void OpenPane(FrameworkElement pane)
    {
        if (!Enabled) return;
        var shift = new TranslateTransform();
        pane.RenderTransform = shift;
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(165))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
        Reveal(pane);
    }

    internal static void Reveal(UIElement target)
    {
        if (!Enabled) return;
        target.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.68, 1, TimeSpan.FromMilliseconds(145))
        {
            FillBehavior = FillBehavior.Stop
        });
    }
}
