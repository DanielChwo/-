using System.Windows;

namespace LessonRelay.Wpf;

public static class WorkspaceChrome
{
    public static readonly DependencyProperty IsCurrentProperty = DependencyProperty.RegisterAttached(
        "IsCurrent", typeof(bool), typeof(WorkspaceChrome), new FrameworkPropertyMetadata(false));
    public static bool GetIsCurrent(DependencyObject target) => (bool)target.GetValue(IsCurrentProperty);
    public static void SetIsCurrent(DependencyObject target, bool value) => target.SetValue(IsCurrentProperty, value);

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.RegisterAttached(
        "IsCompact", typeof(bool), typeof(WorkspaceChrome), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
    public static bool GetIsCompact(DependencyObject target) => (bool)target.GetValue(IsCompactProperty);
    public static void SetIsCompact(DependencyObject target, bool value) => target.SetValue(IsCompactProperty, value);
}
