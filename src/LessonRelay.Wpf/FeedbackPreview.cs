using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace LessonRelay.Wpf;

internal static class FeedbackPreview
{
    private static readonly Regex Inline = new(@"\*\*(?<bold>[^*]+)\*\*|`(?<code>[^`]+)`", RegexOptions.Compiled);

    public static string Body(string content, string performance, string homework, string? focus) =>
        $"## 课堂内容\n{content}\n\n## 学生表现\n{performance}\n\n## 课后作业\n{homework}" +
        (string.IsNullOrWhiteSpace(focus) ? "" : $"\n\n## 下次重点\n{focus}");

    public static void Show(Window owner, string title, string markdown)
    {
        var view = new FlowDocumentScrollViewer { Document = Document(markdown), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var dialog = new Window
        {
            Owner = owner, Title = title, Width = 650, Height = 570, MinWidth = 490, MinHeight = 420,
            Style = (Style)owner.FindResource("WindowStyle"), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, Content = view
        };
        dialog.ShowDialog();
    }

    public static FlowDocument Document(string markdown)
    {
        var document = new FlowDocument { PagePadding = new Thickness(15), FontSize = 14 };
        foreach (var raw in markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw;
            var p = new Paragraph { Margin = new Thickness(0, 0, 0, 5) };
            var header = Regex.Match(line, @"^(#{1,3})\s+");
            if (header.Success)
            {
                line = line[header.Length..];
                p.FontSize = 19;
                p.FontWeight = FontWeights.SemiBold;
                p.Margin = new Thickness(0, 8, 0, 5);
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                p.Margin = new Thickness(14, 0, 0, 5);
                line = "• " + line[2..];
            }
            AddInline(p, line);
            document.Blocks.Add(p);
        }
        return document;
    }

    private static void AddInline(Paragraph p, string line)
    {
        var pos = 0;
        foreach (Match match in Inline.Matches(line))
        {
            p.Inlines.Add(new Run(line[pos..match.Index]));
            if (match.Groups["bold"].Success)
                p.Inlines.Add(new Bold(new Run(match.Groups["bold"].Value)));
            else
                p.Inlines.Add(new Run(match.Groups["code"].Value) { FontFamily = new System.Windows.Media.FontFamily("Consolas") });
            pos = match.Index + match.Length;
        }
        p.Inlines.Add(new Run(line[pos..]));
    }
}
