using Avalonia.Controls;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using System;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Element
{
    /// <summary>Edits the value that an animated property has at the playhead.</summary>
    internal class ValueEditor : StackPanel
    {
        private readonly Action refresh;

        /// <param name="isCompact">Leaves out the separate numbers of colors</param>
        public ValueEditor(MainViewModel vm, AnimatedProperty property, bool isCompact)
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal;
            Spacing = 3;
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;

            double[] GetValue() => property.GetValue(vm.CurrentFrame);
            void SetValue(double[] value) => vm.SetValue(property, value);

            var kind = property.Kind;
            var isColor = kind == ValueKind.Color;

            ColorBox? colorBox = null;
            if (isColor)
            {
                colorBox = new ColorBox();
                colorBox.ValueChanged += SetValue;
                colorBox.Completed += vm.Commit;
                Children.Add(colorBox);
            }

            NumberBox[] boxes = isColor && isCompact ? [] : kind.Components.Select((name, i) =>
            {
                var box = new NumberBox
                {
                    Width = isColor ? 38 : 60,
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
                box.Completed += vm.Commit;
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
