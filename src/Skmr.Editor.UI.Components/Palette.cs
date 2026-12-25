using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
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
        /// <summary>What can be changed and what is switched on</summary>
        public static IBrush Accent { get; } = Create(0x78, 0x96, 0xF0);
        /// <summary>The accent below the mouse</summary>
        public static IBrush AccentHover { get; } = Create(0x93, 0xAB, 0xF3);
        /// <summary>Text and symbols on the accent, light ones could not be read there</summary>
        public static IBrush OnAccent { get; } = Create(0x05, 0x05, 0x05);
        /// <summary>The empty part of a slider, and controls that are disabled</summary>
        public static IBrush Groove { get; } = Create(0x40, 0x40, 0x40);
        /// <summary>Menus, tool tips and everything else that is above the rest</summary>
        public static IBrush Popup { get; } = Create(0x2B, 0x2B, 0x2B);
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

        /// <summary>Makes it the most important button, or shows that something is switched on.</summary>
        public static void SetAccent(Button button, bool isAccent = true)
        {
            button.Classes.Set("accent", isAccent);
            button.Background = Item;
        }

        public static ComboBox CreateComboBox() => new() { FontSize = 11, MinHeight = 0, Height = 22, Padding = new(6, 0), Width = 123 };

        /// <returns>The text for a button or menu that shows a name of the user, where an underscore would be the mark of an access key</returns>
        public static string Escape(string text) => text.Replace("_", "__");

        /// <summary>Buttons do not take the focus, otherwise the space key would press them instead of playing.</summary>
        /// <param name="icon">Lines in an area of 20 x 20, shown before the text</param>
        public static Button CreateButton(string text, string? toolTip, Action click, string? icon = null)
        {
            var button = new Button
            {
                Content = icon is null ? Escape(text) : CreateContent(text, icon),
                FontSize = 12,
                Padding = new(6, 2),
                MinWidth = 22,
                Focusable = false,
                Background = Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (toolTip is not null) ToolTip.SetTip(button, toolTip);
            button.Click += (_, _) => click();
            return button;
        }

        /// <summary>For a context menu</summary>
        public static MenuItem CreateMenuItem(string text, bool isEnabled, Action action)
        {
            var item = new MenuItem { Header = text, IsEnabled = isEnabled };
            item.Click += (_, _) => action();
            return item;
        }

        /// <summary>A small round button for something with a name that the user has chosen, such as a tag</summary>
        public static Button CreateChip(string text, string? toolTip, Action click)
        {
            var button = CreateButton(text, toolTip, click);
            button.Background = Popup;
            button.FontSize = 11;
            button.CornerRadius = new(10);
            button.Padding = new(8, 2);
            button.Margin = new(0, 0, 4, 4);
            return button;
        }

        private static Control CreateContent(string text, string icon)
        {
            var path = new Path { Data = Geometry.Parse("M0,0 M20,20 " + icon), Width = 20, Height = 20, StrokeThickness = 1.6 };
            // The color of the text depends on the button and the mouse
            path.Bind(Shape.StrokeProperty, path.GetObservable(TextElement.ForegroundProperty));
            var view = new Viewbox { Width = 14, Height = 14, Child = path };
            return text.Length == 0 ? view : new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { view, new TextBlock { Text = text } },
            };
        }
    }
}
