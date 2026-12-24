using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using Skmr.Editor.MotionGraphics.UI.Writing;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Writing
{
    /// <summary>How the formats of a language look</summary>
    internal class TextTheme
    {
        public static FontFamily CodeFont { get; } = new("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace");

        /// <summary>For text that is read</summary>
        public static TextTheme Prose { get; } = new() { FontSize = 15, LineHeight = 1.6 };

        /// <summary>For text in which every character has the same width</summary>
        public static TextTheme Code { get; } = new() { Font = CodeFont, FontSize = 13, LineHeight = 1.45 };

        public FontFamily Font { get; init; } = FontFamily.Default;
        public double FontSize { get; init; }

        /// <summary>Compared to the size of the font</summary>
        public double LineHeight { get; init; }

        public static IBrush GetBrush(TextColor color) => color switch
        {
            TextColor.Dim => Palette.DimText,
            TextColor.Accent => Palette.Accent,
            TextColor.Keyword => Palette.Keyword,
            TextColor.Name => Palette.Name,
            TextColor.Number => Palette.Number,
            TextColor.Text => Palette.String,
            TextColor.Comment => Palette.Comment,
            _ => Palette.Text,
        };

        /// <param name="width">Longer lines are wrapped</param>
        public TextLayout CreateLayout(string text, IReadOnlyList<TextSpan> spans, double width)
        {
            var overrides = spans.Where(x => x.Length > 0).Select(x => new ValueSpan<TextRunProperties>(x.Start, x.Length, CreateProperties(x.Format))).ToArray();
            return new TextLayout(text, new Typeface(Font), FontSize, Palette.Text, textWrapping: TextWrapping.Wrap,
                maxWidth: width, lineHeight: GetLineHeight(spans), textStyleOverrides: overrides);
        }

        public double GetLineHeight(IReadOnlyList<TextSpan> spans) => Math.Round(FontSize * LineHeight * spans.Select(x => x.Format.Scale).DefaultIfEmpty(1).Max());

        private GenericTextRunProperties CreateProperties(TextFormat format)
        {
            var typeface = new Typeface(format.IsCode ? CodeFont : Font, format.IsItalic ? FontStyle.Italic : FontStyle.Normal, format.IsBold ? FontWeight.Bold : FontWeight.Normal);
            // Fonts for code are larger than others of the same size
            var size = FontSize * format.Scale * (format.IsCode && Font != CodeFont ? 0.9 : 1);
            return new GenericTextRunProperties(typeface, size, format.IsStruck ? TextDecorations.Strikethrough : null, GetBrush(format.Color));
        }
    }
}
