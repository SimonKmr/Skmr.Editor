using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace Skmr.Editor.UI.Components
{
    /// <summary>
    /// The colors of <see cref="Palette"/> for all controls of Avalonia, so that sliders, check boxes, lists and text fields look like the rest.
    /// STYLEGUIDE.md describes when to use which color.
    /// </summary>
    public class EditorTheme : Styles
    {
        public EditorTheme()
        {
            // Without an accent the theme takes the one of the operating system, which is different on every computer
            var colors = new ColorPaletteResources
            {
                Accent = GetColor(Palette.Accent),
                BaseHigh = GetColor(Palette.Text),
                ChromeMediumLow = GetColor(Palette.Popup),
            };
            Add(new FluentTheme { Palettes = { [ThemeVariant.Dark] = colors } });

            // Resources of these styles are found before the ones of the theme
            AddSlider();
            AddCheckBox();
            AddLists();
            AddTextBox();
            AddAccentButton();
        }

        /// <summary>For the start of a program, instead of adding another theme</summary>
        public static void Apply(Application application)
        {
            application.Styles.Add(new EditorTheme());
            application.RequestedThemeVariant = ThemeVariant.Dark;
        }

        private void AddSlider()
        {
            foreach (var state in new[] { "", "PointerOver", "Pressed" })
            {
                Resources["SliderThumbBackground" + state] = state == "PointerOver" ? Palette.AccentHover : Palette.Accent;
                Resources["SliderTrackFill" + state] = Palette.Groove;
                Resources["SliderTrackValueFill" + state] = Palette.Accent;
            }
            Resources["SliderTrackFillDisabled"] = Palette.Item;
            Resources["SliderTrackValueFillDisabled"] = Palette.Groove;
            Resources["SliderThumbBackgroundDisabled"] = Palette.Groove;

            // The original one needs much space around it, so that it would be cut off in narrow rows
            Resources["SliderPreContentMargin"] = new GridLength(3);
            Resources["SliderPostContentMargin"] = new GridLength(3);
            Resources["SliderHorizontalHeight"] = 20.0;
            Resources["SliderHorizontalThumbWidth"] = 14.0;
            Resources["SliderHorizontalThumbHeight"] = 14.0;
        }

        private void AddCheckBox()
        {
            // Indeterminate means that only some of several things are checked
            foreach (var isOn in new[] { "Checked", "Indeterminate" })
            {
                foreach (var state in new[] { "", "PointerOver", "Pressed" })
                {
                    var fill = state == "PointerOver" ? Palette.AccentHover : Palette.Accent;
                    Resources["CheckBoxCheckBackgroundFill" + isOn + state] = fill;
                    Resources["CheckBoxCheckBackgroundStroke" + isOn + state] = fill;
                    Resources["CheckBoxCheckGlyphForeground" + isOn + state] = Palette.OnAccent;
                }
                Resources["CheckBoxCheckBackgroundFill" + isOn + "Disabled"] = Palette.Groove;
                Resources["CheckBoxCheckBackgroundStroke" + isOn + "Disabled"] = Palette.Groove;
                Resources["CheckBoxCheckGlyphForeground" + isOn + "Disabled"] = Palette.DimText;
            }
            Resources["CheckBoxCheckBackgroundStrokeUnchecked"] = Palette.DimText;
            Resources["CheckBoxCheckBackgroundStrokeUncheckedPointerOver"] = Palette.Text;
            Resources["CheckBoxCheckBackgroundStrokeUncheckedPressed"] = Palette.Accent;
            Resources["CheckBoxCheckBackgroundStrokeUncheckedDisabled"] = Palette.Groove;
            Resources["CheckBoxCheckBackgroundFillUncheckedPressed"] = Palette.Selected;
        }

        private void AddLists()
        {
            foreach (var state in new[] { "", "PointerOver", "Pressed" })
            {
                Resources["ComboBoxItemBackgroundSelected" + state] = Palette.Selected;
                Resources["TreeViewItemBackgroundSelected" + state] = Palette.Selected;
            }
            // List boxes
            foreach (var level in new[] { "Low", "Medium", "High" }) Resources["SystemControlHighlightListAccent" + level + "Brush"] = Palette.Selected;
        }

        // The accent would be too bright behind the text
        private void AddTextBox() => Resources["TextControlSelectionHighlightColor"] = Palette.Selected;

        private void AddAccentButton()
        {
            foreach (var state in new[] { "", "PointerOver", "Pressed" })
            {
                Resources["AccentButtonBackground" + state] = state == "PointerOver" ? Palette.AccentHover : Palette.Accent;
                Resources["AccentButtonForeground" + state] = Palette.OnAccent;
            }
        }

        private static Color GetColor(IBrush brush) => ((ISolidColorBrush)brush).Color;
    }
}
