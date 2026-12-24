using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using System.Collections.Generic;
using System.Globalization;

namespace Skmr.Editor.UI.Components.Text.Markdown
{
    /// <summary>Shows a Markdown text without the characters that describe its formats.</summary>
    public class MarkdownView : UserControl
    {
        private static readonly double[] headingScales = [1.9, 1.5, 1.2, 1.05, 1, 1];

        private readonly TextTheme theme;
        private readonly StackPanel content;

        // Only the blocks that changed are created again
        private Dictionary<string, Queue<Control>> controls = [];

        public MarkdownView(TextTheme theme, double maximumTextWidth = double.PositiveInfinity)
        {
            this.theme = theme;
            content = new StackPanel { Margin = new(16, 16, 16, 64), MaxWidth = maximumTextWidth };
            Content = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content };
        }

        public void Show(IReadOnlyList<string> lines)
        {
            var used = new Dictionary<string, Queue<Control>>();
            var children = new List<Control>();
            foreach (var block in MarkdownParser.Read(lines))
            {
                var control = controls.TryGetValue(block.Source, out var old) && old.TryDequeue(out var same) ? same : Create(block);
                if (!used.TryGetValue(block.Source, out var queue)) used.Add(block.Source, queue = new Queue<Control>());
                queue.Enqueue(control);
                children.Add(control);
            }
            controls = used;

            // Everything at the beginning and the end that stays the same is not touched
            var first = 0;
            while (first < children.Count && first < content.Children.Count && children[first] == content.Children[first]) first++;
            var last = 0;
            while (last < children.Count - first && last < content.Children.Count - first && children[^(last + 1)] == content.Children[^(last + 1)]) last++;
            content.Children.RemoveRange(first, content.Children.Count - first - last);
            content.Children.InsertRange(first, children.GetRange(first, children.Count - first - last));
        }

        private Control Create(MarkdownBlock block) => block switch
        {
            MarkdownHeading heading => CreateHeading(heading),
            MarkdownParagraph paragraph => CreateText(paragraph.Text, new(0, 0, 0, theme.FontSize * 0.8)),
            MarkdownList list => CreateList(list),
            MarkdownQuote quote => new Border
            {
                BorderBrush = Palette.Accent,
                BorderThickness = new(3, 0, 0, 0),
                Padding = new(14, 4, 0, 0),
                Margin = new(0, 0, 0, theme.FontSize * 0.8),
                Child = CreateBlocks(quote.Blocks),
            },
            MarkdownCode code => new Border
            {
                Background = Palette.Item,
                CornerRadius = new(4),
                Padding = new(12, 10),
                Margin = new(0, 0, 0, theme.FontSize * 0.8),
                Child = new SelectableTextBlock { Text = code.Text, FontFamily = TextTheme.CodeFont, FontSize = theme.FontSize * 0.9, Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap },
            },
            _ => new Border { Height = 1, Background = Palette.DimText, Opacity = 0.5, Margin = new(0, theme.FontSize * 0.8, 0, theme.FontSize * 1.6) },
        };

        private StackPanel CreateBlocks(IReadOnlyList<MarkdownBlock> blocks)
        {
            var panel = new StackPanel();
            foreach (var block in blocks) panel.Children.Add(Create(block));
            return panel;
        }

        private SelectableTextBlock CreateHeading(MarkdownHeading heading)
        {
            var scale = headingScales[heading.Level - 1];
            var text = CreateText(heading.Text, new(0, theme.FontSize * 0.6, 0, theme.FontSize * 0.5), scale);
            text.FontWeight = FontWeight.Bold;
            return text;
        }

        private StackPanel CreateList(MarkdownList list)
        {
            var panel = new StackPanel();
            var number = list.FirstNumber;
            foreach (var item in list.Items)
            {
                Control marker = item.IsDone is bool isDone ? CreateBox(isDone) : new TextBlock
                {
                    Text = number is null ? "•" : string.Create(CultureInfo.InvariantCulture, $"{number}."),
                    FontSize = theme.FontSize,
                    LineHeight = theme.FontSize * theme.LineHeight,
                    Foreground = Palette.Accent,
                };
                number++;
                marker.Margin = new(4, 0, 10, 0);
                var blocks = CreateBlocks(item.Blocks);
                Grid.SetColumn(blocks, 1);
                panel.Children.Add(new Grid { ColumnDefinitions = new("Auto,*"), MinHeight = theme.FontSize * theme.LineHeight, Children = { marker, blocks } });

                // Lists stand closer together than paragraphs
                foreach (var text in blocks.Children) if (text is SelectableTextBlock) text.Margin = new(0, 0, 0, 4);
            }
            panel.Margin = new(0, 0, 0, theme.FontSize * 0.6);
            return panel;
        }

        private Border CreateBox(bool isDone) => new()
        {
            Width = 14,
            Height = 14,
            BorderBrush = isDone ? Palette.Accent : Palette.DimText,
            BorderThickness = new(1.5),
            CornerRadius = new(2),
            Background = isDone ? Palette.Accent : null,
            VerticalAlignment = VerticalAlignment.Top,
            RenderTransform = new TranslateTransform(0, (theme.FontSize * theme.LineHeight - 14) / 2),
        };

        private SelectableTextBlock CreateText(string text, Thickness margin, double scale = 1)
        {
            var size = theme.FontSize * scale;
            var result = new SelectableTextBlock
            {
                FontFamily = theme.Font,
                FontSize = size,
                LineHeight = size * (scale > 1 ? 1.3 : theme.LineHeight),
                Foreground = Palette.Text,
                SelectionBrush = Palette.Selected,
                TextWrapping = TextWrapping.Wrap,
                Margin = margin,
                Inlines = [],
            };
            foreach (var part in MarkdownInlines.Read(text))
            {
                if (part.IsMarker) continue;
                var isCode = part.Style.HasFlag(MarkdownStyle.Code);
                var isLink = part.Style.HasFlag(MarkdownStyle.Link);
                var run = new Run(text.Substring(part.Start, part.Length));
                if (part.Style.HasFlag(MarkdownStyle.Bold)) run.FontWeight = FontWeight.Bold;
                if (part.Style.HasFlag(MarkdownStyle.Italic)) run.FontStyle = FontStyle.Italic;
                if (isCode) (run.FontFamily, run.FontSize, run.Foreground) = (TextTheme.CodeFont, size * 0.9, TextTheme.GetBrush(TextColor.Text));
                if (isLink) run.Foreground = Palette.Accent;
                run.TextDecorations = part.Style.HasFlag(MarkdownStyle.Struck) ? TextDecorations.Strikethrough : isLink ? TextDecorations.Underline : null;
                result.Inlines.Add(run);
            }
            return result;
        }
    }
}
