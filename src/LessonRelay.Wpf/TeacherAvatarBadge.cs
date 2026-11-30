using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LessonRelay.Wpf;

public sealed class TeacherAvatarBadge : Border
{
    private readonly TextBlock initials = new()
    {
        Text = "师", Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold, FontSize = 16
    };
    private readonly SolidColorBrush fallback = new(Color.FromRgb(49, 103, 96));

    public TeacherAvatarBadge()
    {
        Width = Height = 44;
        CornerRadius = new CornerRadius(22);
        Background = fallback;
        Child = initials;
    }

    public void SetPhoto(string? name, byte[]? content)
    {
        initials.Text = string.IsNullOrWhiteSpace(name) ? "师" : name.Trim()[..1];
        Background = fallback;
        Child = initials;
        if (content is null) return;
        try
        {
            using var stream = new MemoryStream(content);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            Child = null;
        }
        catch (Exception e) when (e is FileFormatException or NotSupportedException or IOException or InvalidOperationException)
        {
            // Keep the default badge if a saved image cannot be decoded.
        }
    }
}
