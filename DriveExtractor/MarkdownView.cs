using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using FontStyle = Windows.UI.Text.FontStyle;

namespace DriveExtractor;

// Render remote and local notes as native controls. Never execute HTML, load images, or navigate.
internal static class MarkdownView
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().DisableHtml().Build();

    public static FrameworkElement Render(string markdown) => Blocks(Markdown.Parse(markdown, Pipeline));

    private static StackPanel Blocks(ContainerBlock blocks)
    {
        var panel = new StackPanel { Spacing = 9 };
        foreach (var block in blocks)
        {
            if (block is ListBlock list)
            {
                int number = int.TryParse(list.OrderedStart, out var start) ? start : 1;
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
                    row.Children.Add(new TextBlock { Text = list.IsOrdered ? $"{number++}." : "•", MinWidth = 12 });
                    var content = Blocks(item);
                    Grid.SetColumn(content, 1);
                    row.Children.Add(content);
                    panel.Children.Add(row);
                }
            }
            else if (block is QuoteBlock quote)
            {
                panel.Children.Add(new Border
                {
                    BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 0, 0, 0),
                    BorderBrush = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"],
                    Child = Blocks(quote)
                });
            }
            else if (block is LeafBlock leaf)
            {
                var text = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                if (leaf is HeadingBlock heading)
                {
                    text.FontWeight = FontWeights.SemiBold;
                    text.FontSize = heading.Level switch { 1 => 22, 2 => 19, _ => 16 };
                    text.Margin = new Thickness(0, 6, 0, 0);
                }
                if (leaf is CodeBlock code)
                {
                    text.FontFamily = new FontFamily("Consolas");
                    text.Text = code.Lines.ToString();
                }
                else if (leaf.Inline != null) AddInlines(text.Inlines, leaf.Inline);
                else continue;
                panel.Children.Add(text);
            }
        }
        return panel;
    }

    private static void AddInlines(InlineCollection target, ContainerInline container)
    {
        foreach (var item in container)
        {
            switch (item)
            {
                case LiteralInline literal:
                    target.Add(new Run { Text = literal.Content.ToString() });
                    break;
                case HtmlEntityInline entity:
                    target.Add(new Run { Text = entity.Transcoded.ToString() });
                    break;
                case CodeInline code:
                    target.Add(new Run { Text = code.Content, FontFamily = new FontFamily("Consolas") });
                    break;
                case LineBreakInline { IsHard: true }:
                    target.Add(new LineBreak());
                    break;
                case LineBreakInline:
                    target.Add(new Run { Text = " " });
                    break;
                case AutolinkInline url:
                    target.Add(new Run { Text = url.Url });
                    break;
                case ContainerInline nested:
                    var span = new Span();
                    if (nested is EmphasisInline emphasis)
                    {
                        if (emphasis.DelimiterCount >= 2) span.FontWeight = FontWeights.Bold;
                        if (emphasis.DelimiterCount % 2 == 1) span.FontStyle = FontStyle.Italic;
                    }
                    AddInlines(span.Inlines, nested);
                    target.Add(span);
                    break;
            }
        }
    }
}
