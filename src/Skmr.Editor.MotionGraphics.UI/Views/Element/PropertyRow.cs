using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Element
{
    /// <summary>
    /// A name with an editor. Leaves the same space at both sides as <see cref="AnimatedPropertyRow"/>, so that all rows are aligned.
    /// </summary>
    internal class PropertyRow : DockPanel
    {
        public const double RowHeight = 24;

        protected StackPanel Left { get; } = new() { Width = 24, Orientation = Orientation.Horizontal };
        protected StackPanel Right { get; } = new() { Width = 72, Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

        public PropertyRow(string name, Control editor)
        {
            // Without a background only the text would react to the mouse
            Background = Brushes.Transparent;
            Height = RowHeight;

            editor.Margin = new(4, 0);
            editor.VerticalAlignment = VerticalAlignment.Center;

            SetDock(Right, Dock.Right);
            SetDock(editor, Dock.Right);
            Children.AddRange(
            [
                Left,
                Right,
                editor,
                new TextBlock
                {
                    Text = name,
                    FontSize = 11,
                    Foreground = Palette.DimText,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            ]);
        }
    }

    /// <summary>
    /// Everything to edit an animated property: stopwatch, name, value and keyframe buttons.
    /// Used by the timeline and by the properties of the layer, so that both always look and work the same.
    /// </summary>
    internal class AnimatedPropertyRow : PropertyRow
    {
        private readonly MainViewModel vm;
        private readonly AnimatedProperty property;
        private readonly ValueEditor editor;
        private readonly Button stopwatch;
        private readonly Button toggle;

        public AnimatedPropertyRow(MainViewModel vm, Layer layer, AnimatedProperty property)
            : this(vm, layer, property, new ValueEditor(vm, property)) { }

        private AnimatedPropertyRow(MainViewModel vm, Layer layer, AnimatedProperty property, ValueEditor editor) : base(property.Name, editor)
        {
            this.vm = vm;
            this.property = property;
            this.editor = editor;

            stopwatch = Palette.CreateButton("◷", "Animate this property", () => vm.ToggleAnimation(property));
            Left.Children.Add(stopwatch);

            toggle = Palette.CreateButton("◆", "Add or remove a keyframe", () => vm.ToggleKeyframe(property, vm.CurrentFrame));
            Right.Children.AddRange(
            [
                Palette.CreateButton("◂", "Previous keyframe", () => vm.GoToNextKeyframe(property, false)),
                toggle,
                Palette.CreateButton("▸", "Next keyframe", () => vm.GoToNextKeyframe(property, true)),
            ]);

            PointerPressed += (_, _) =>
            {
                vm.SelectLayer(layer);
                if (property.IsAnimated) vm.SelectKeyframes(property.Keyframes);
            };
            Refresh();
        }

        /// <summary>Shows the state at the playhead.</summary>
        public void Refresh()
        {
            var isSelected = property.Keyframes.Any(vm.SelectedKeyframes.Contains);
            Background = isSelected ? Palette.Selected : Brushes.Transparent;
            stopwatch.Foreground = property.IsAnimated ? Palette.Accent : Palette.DimText;
            toggle.Foreground = property.GetKeyframe(vm.CurrentFrame) is not null ? Palette.Accent : Palette.DimText;

            // Keeps its place, so that the values stay aligned
            Right.Opacity = property.IsAnimated ? 1 : 0;
            Right.IsHitTestVisible = property.IsAnimated;
            editor.Refresh();
        }
    }
}
