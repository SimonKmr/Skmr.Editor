using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using System;

namespace Skmr.Editor.UI.Components
{
    public static class Palette
    {
        public static IBrush Border { get; } = Create(0x20, 0x20, 0x20);
        public static IBrush Background { get; } = Create(0x10, 0x10, 0x10);
        public static IBrush Track { get; } = Create(0x05, 0x05, 0x05);
        public static IBrush Item { get; } = Create(0x20, 0x20, 0x20);
        public static IBrush Selected { get; } = Create(0x2C, 0x34, 0x4C);
        public static IBrush Text { get; } = Create(0xE0, 0xE0, 0xE0);
        public static IBrush DimText { get; } = Create(0x90, 0x90, 0x90);
        public static IBrush Accent { get; } = Create(0x78, 0x96, 0xF0);
        public static IBrush Keyframe { get; } = Create(0xA0, 0xA0, 0xB0);
        public static IBrush Layer { get; } = Create(0x3C, 0x48, 0x70);
        /// <summary>A composition in another one</summary>
        public static IBrush Graphic { get; } = Create(0x3F, 0x6B, 0x5C);
        public static IBrush GraphicAccent { get; } = Create(0x78, 0xC8, 0xA8);
        public static IBrush Sound { get; } = Create(0x6B, 0x53, 0x2E);
        public static IBrush SoundAccent { get; } = Create(0xD9, 0xA8, 0x58);
        /// <summary>Already rendered</summary>
        public static IBrush Cached { get; } = Create(0x3F, 0xC0, 0x50);
        /// <summary>Where something snaps to</summary>
        public static IBrush Snap { get; } = Create(0xF0, 0xB0, 0x50);
        public static IBrush Graph { get; } = new ImmutableSolidColorBrush(new Color(60, 0x78, 0x96, 0xF0));
        public static IBrush Error { get; } = Create(0xF0, 0x80, 0x80);

        // Text of a programming language
        public static IBrush Keyword { get; } = Create(0xC5, 0x8F, 0xE0);
        public static IBrush Name { get; } = Create(0x7C, 0xC4, 0xD8);
        public static IBrush Number { get; } = Create(0xE0, 0xB0, 0x70);
        public static IBrush String { get; } = Create(0x9C, 0xC4, 0x88);
        public static IBrush Comment { get; } = Create(0x70, 0x80, 0x70);

        public static IBrush WithAlpha(byte alpha) => new ImmutableSolidColorBrush(new Color(alpha, 255, 255, 255));

        private static IBrush Create(byte r, byte g, byte b) => new ImmutableSolidColorBrush(new Color(255, r, g, b));

        public static TextBlock CreateTitle(string text) => new()
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = Text,
            Margin = new(8, 10, 8, 4),
        };

        public static ComboBox CreateComboBox() => new() { FontSize = 11, MinHeight = 0, Height = 22, Padding = new(6, 0), Width = 123 };

        /// <summary>Buttons do not take the focus, otherwise the space key would press them instead of playing.</summary>
        public static Button CreateButton(string text, string? toolTip, Action click)
        {
            var button = new Button
            {
                Content = text,
                FontSize = 12,
                Padding = new(6, 2),
                MinWidth = 22,
                Focusable = false,
                Background = Brushes.Transparent,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            if (toolTip is not null) ToolTip.SetTip(button, toolTip);
            button.Click += (_, _) => click();
            return button;
        }
    }
}
