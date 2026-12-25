using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.Director.Rules;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>A slider or check box for every variable of the rules. They change the text of the rules.</summary>
    internal class RuleVariables : StackPanel
    {
        private readonly RulesViewModel vm;
        private readonly StackPanel items = new() { Spacing = 3 };
        private readonly TextBlock hint = new() { FontSize = 11, Foreground = Palette.DimText, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new(0, 6, 0, 8) };
        private readonly Dictionary<string, Action<Variable>> updates = [];
        private Variable[] shown = [];
        private bool isUpdating;

        public RuleVariables(RulesViewModel vm)
        {
            this.vm = vm;
            var title = Palette.CreateTitle("Variables");
            title.Margin = new(0, 10, 0, 4);
            var origin = CreateText("from the rules");
            origin.Margin = new(0, 10, 0, 4);
            Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { title.Col(0), origin.Col(1) } });
            Children.Add(items);
            Children.Add(hint);
            vm.Changed += Update;
            Update();
        }

        private void Update()
        {
            var variables = vm.File.Variables;
            // New sliders also report the value to which they are limited
            isUpdating = true;
            // Only the values change while a slider is dragged
            if (!variables.Select(WithoutValue).SequenceEqual(shown))
            {
                shown = [.. variables.Select(WithoutValue)];
                items.Children.Clear();
                updates.Clear();
                foreach (var variable in variables) items.Children.Add(Create(variable));
            }
            foreach (var variable in variables) updates[variable.Name](variable);
            isUpdating = false;
            hint.Text = vm.File.Problems.Count == 0 ? "The plan decides what is shown, the rules which parts of the videos may fill the gaps."
                : vm.Valid is null ? "The rules contain errors. Until all of them are gone, everything in the videos may fill the gaps."
                : "The rules contain errors. The example keeps its last state until all of them are gone.";
        }

        private static Variable WithoutValue(Variable variable) => variable switch
        {
            Variable<int> x => x with { Value = 0 },
            Variable<float> x => x with { Value = 0 },
            Variable<TimeSpan> x => x with { Value = default },
            Variable<bool> x => x with { Value = false },
            _ => variable,
        };

        private Control Create(Variable variable) => variable switch
        {
            Variable<bool> x => CreateCheckBox(x),
            Variable<int> x => CreateNumber(x, x => ((Variable<int>)x).Value, x.Minimum, x.Maximum, x => ((int)x).ToString(CultureInfo.InvariantCulture), -int.MaxValue, int.MaxValue),
            Variable<float> x => CreateNumber(x, x => ((Variable<float>)x).Value, x.Minimum, x.Maximum, x => Write((float)x), -1e9, 1e9),
            Variable<TimeSpan> x => CreateNumber(x, x => ((Variable<TimeSpan>)x).Value.TotalSeconds, x.Minimum?.TotalSeconds, x.Maximum?.TotalSeconds, WriteTime, -1e6, 1e6),
            _ => throw new NotSupportedException(variable.GetType().Name),
        };

        // The shortest text for exactly this value, otherwise the end of a range could be outside of it. Without an exponent, which rules do not know
        private static string Write(float value) => decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture).ToString("0.############################", CultureInfo.InvariantCulture);

        private static string WriteTime(double seconds)
        {
            var exact = Math.Round(seconds * TimeSpan.TicksPerSecond) is var ticks ? (decimal)ticks / TimeSpan.TicksPerSecond : 0;
            var minutes = exact / 60;
            return Math.Abs(minutes) >= 1 && decimal.Round(minutes, 2) == minutes ? $"{WriteDecimal(minutes)}min" : $"{WriteDecimal(exact)}s";
        }

        private static string WriteDecimal(decimal value) => value.ToString("0.#######", CultureInfo.InvariantCulture);

        private static TextBlock CreateText(string text) => new() { Text = text, FontSize = 12, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center };

        private Grid CreateCheckBox(Variable<bool> variable)
        {
            var box = new CheckBox { MinWidth = 0, Margin = new(0, -4), Focusable = false };
            box.IsCheckedChanged += (_, _) =>
            {
                if (!isUpdating) vm.SetVariable(variable.Name, box.IsChecked == true ? "true" : "false");
            };
            updates[variable.Name] = x => box.IsChecked = ((Variable<bool>)x).Value;
            return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { CreateText(variable.Label).Col(0), box.Col(1) } };
        }

        /// <param name="write">For the text of the rules</param>
        /// <param name="lowest">What can be entered if there is no range</param>
        private Control CreateNumber(Variable variable, Func<Variable, double> get, double? minimum, double? maximum, Func<double, string> write, double lowest, double highest)
        {
            var isInteger = variable is Variable<int>;
            var current = double.NaN;
            void Set(double value)
            {
                if (isUpdating || value == current) return;
                vm.SetVariable(variable.Name, write(value), isCompleted: false);
            }

            if (minimum is not double start || maximum is not double end)
            {
                var box = new NumberBox { Minimum = lowest, Maximum = highest, IsInteger = isInteger, Step = isInteger ? 0.1 : 0.05, Width = 70 };
                box.ValueChanged += x => Set(Math.Round(x, 3));
                box.Completed += vm.Commit;
                updates[variable.Name] = x => box.Value = current = get(x);
                var unit = CreateText(variable is Variable<TimeSpan> ? "s" : "");
                unit.Margin = new(4, 0, 0, 0);
                return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Children = { CreateText(variable.Label).Col(0), box.Col(1), unit.Col(2) } };
            }

            var text = CreateText("");
            text.Foreground = Palette.Text;
            var slider = new Slider { Minimum = start, Maximum = end, Focusable = false };
            var step = isInteger ? 1 : GetStep(end - start);
            var digits = Math.Clamp((int)Math.Ceiling(-Math.Log10(step)), 0, 15);
            var isChanged = false;
            slider.PropertyChanged += (_, e) =>
            {
                if (e.Property != RangeBase.ValueProperty || isUpdating) return;
                var value = Math.Clamp(Math.Round(Math.Round(slider.Value / step) * step, digits), start, end);
                if (value == current) return;
                isChanged = true;
                Set(value);
            };
            void Complete()
            {
                if (!isChanged) return;
                isChanged = false;
                vm.Commit();
            }
            slider.AddHandler(PointerReleasedEvent, (_, _) => Complete(), RoutingStrategies.Bubble, handledEventsToo: true);
            slider.AddHandler(PointerCaptureLostEvent, (_, _) => Complete(), RoutingStrategies.Bubble, handledEventsToo: true);
            updates[variable.Name] = x =>
            {
                slider.Value = current = get(x);
                // 2s in the rules, but 2 s for reading
                text.Text = variable is Variable<TimeSpan> ? WriteTime(current).Replace("min", " min").Replace("s", " s") : write(current);
            };
            return new StackPanel().With(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { CreateText(variable.Label).Col(0), text.Col(1) } }, slider);
        }

        // About 100 to 250 steps with round numbers
        private static double GetStep(double range)
        {
            var step = Math.Pow(10, Math.Floor(Math.Log10(range / 100)));
            foreach (var factor in new[] { 5, 2 }) if (range / (step * factor) >= 100) return step * factor;
            return step;
        }
    }
}
