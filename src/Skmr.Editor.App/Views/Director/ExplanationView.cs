using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.Director.Rules;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Text;
using System.Linq;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>The calculation of the rules for one place in a video, with its values</summary>
    internal class ExplanationView : StackPanel
    {
        private const double ContentWidth = 470;
        private const double Indent = 16;
        // In characters, longer calculations get their own line
        private const int MaximumLineLength = 56;

        public ExplanationView(CurveExplanation explanation)
        {
            Width = ContentWidth;
            Spacing = 7;

            var use = CreateText(explanation.IsUsable switch { true => "can be used", false => "can not be used", _ => "" }, explanation.IsUsable == true ? Palette.GraphicAccent : Palette.Snap);
            use.FontWeight = FontWeight.SemiBold;
            Children.Add(CreateLine(CreateText(explanation.Place, Palette.DimText), use));
            if (explanation.Reason is not null)
            {
                var reason = CreateText(explanation.Reason, Palette.DimText);
                reason.HorizontalAlignment = HorizontalAlignment.Right;
                Children.Add(reason);
            }

            var steps = explanation.GetSteps();
            var isExcluded = steps.Count > 0 && steps[0].IsSelected == false;
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var isSource = IsSource(step);
                // The result, the way to it, and what it is based on
                if (i > 0 && (steps[i - 1].Kind == ExplanationKind.Scene || isSource && !IsSource(steps[i - 1])))
                {
                    Children.Add(new Border { Height = 1, Background = Palette.Groove });
                }
                AddStep(explanation, step, isExcluded);
            }
        }

        private static bool IsSource(ExplanationStep step) => step.Kind is ExplanationKind.Data or ExplanationKind.Variable;

        private void AddStep(CurveExplanation explanation, ExplanationStep step, bool isExcluded)
        {
            var text = step.Kind == ExplanationKind.Filter ? $"|> {step.Text}" : step.Text;
            var result = step.Calculation.Replace(" * ", " × ").Replace(">=", "≥").Replace("<=", "≤").Replace("!=", "≠");
            if (step.IsCondition)
            {
                var end = step.Value == 1 ? "✓ 1" : "✗ 0";
                result = result is "true" or "false" ? end : $"{result}  {end}";
            }
            var brush = step.Kind switch
            {
                ExplanationKind.Data => Palette.Accent,
                ExplanationKind.Variable => Palette.Snap,
                _ when step.IsUnchanged || step.IsSelected is null => Palette.DimText,
                _ when step.IsSelected == true => Palette.GraphicAccent,
                // In a scene that is found anyway it is not the reason for anything
                _ => isExcluded ? Palette.Error : Palette.DimText,
            };

            var code = CreateText(text, Palette.Text);
            code.FontFamily = TextTheme.CodeFont;
            code.FontSize = 12;
            var value = CreateText(result, brush);
            value.FontSize = 12;
            value.FontWeight = FontWeight.SemiBold;

            var lines = new StackPanel { Spacing = 2, Margin = new Thickness(step.Level * Indent, 0, 0, 0) };
            if (text.Length + result.Length + 2 * step.Level <= MaximumLineLength)
            {
                lines.Children.Add(CreateLine(code, value));
            }
            else
            {
                value.HorizontalAlignment = HorizontalAlignment.Right;
                value.TextAlignment = TextAlignment.Right;
                lines.Children.AddRange([code, value]);
            }
            var note = step.Kind switch
            {
                ExplanationKind.Data => explanation.GetNote(step),
                ExplanationKind.Variable => step.Note is null ? "variable in the settings" : $"variable “{step.Note}” in the settings",
                _ => step.Note,
            };
            if (!string.IsNullOrEmpty(note)) lines.Children.Add(CreateText(note, Palette.DimText));
            Children.Add(lines);
        }

        private static Grid CreateLine(Control left, Control right) => new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,Auto"),
            Children = { left.Col(0), right.Col(2) },
        };

        private static TextBlock CreateText(string text, IBrush brush) => new() { Text = text, FontSize = 11, Foreground = brush, TextWrapping = TextWrapping.Wrap };
    }
}
