using Avalonia.Controls;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Element
{
    /// <summary>Edits the value that an animated property has at the playhead.</summary>
    internal class ValueEditor : StackPanel
    {
        private readonly Action refresh;

        public ValueEditor(MainViewModel vm, AnimatedProperty property)
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal;
            Spacing = 3;
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;

            double[] GetValue() => property.GetValue(vm.Playback.CurrentFrame);
            void SetValue(double[] value) => vm.Keyframes.SetValue(property, value);

            var kind = property.Kind;
            ColorBox? colorBox = null;
            if (kind == ValueKind.Color)
            {
                colorBox = new ColorBox();
                colorBox.ValueChanged += SetValue;
                colorBox.Completed += vm.Document.Commit;
                Children.Add(colorBox);
            }

            NumberBox[] boxes = colorBox is not null ? [] : kind.Components.Select((name, i) =>
            {
                var box = new NumberBox
                {
                    Width = 60,
                    Minimum = kind.Minimum,
                    Maximum = kind.Maximum,
                    IsInteger = kind.IsInteger,
                    // Values between 0 and 1 need small steps, for example the end of a line
                    Step = kind == ValueKind.Float && Math.Abs(GetValue()[i]) <= 1 ? 0.01 : 1,
                };
                if (name != "") ToolTip.SetTip(box, name);
                box.ValueChanged += x =>
                {
                    var value = GetValue();
                    value[i] = x;
                    SetValue(value);
                };
                box.Completed += vm.Document.Commit;
                return box;
            }).ToArray();
            Children.AddRange(boxes);

            refresh = () =>
            {
                var value = GetValue();
                if (colorBox is not null) colorBox.Value = value;
                for (int i = 0; i < boxes.Length; i++) boxes[i].Value = value[i];
            };
            Refresh();
        }

        public void Refresh() => refresh();
    }
}
