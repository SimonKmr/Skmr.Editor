using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.Sound;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.MotionGraphics.UI.Views.Soundbooth
{
    /// <summary>
    /// The waveform of a take in its whole length, or of the one that is being recorded. The parts that are cut off are dark.
    /// </summary>
    /// <param name="canTrim">Shows handles at both ends of the used part</param>
    internal class TakeStrip(SoundboothViewModel vm, bool canTrim) : Control
    {
        private const double BarDistance = 3;
        private const double BarWidth = 2;
        private const double HandleWidth = 3;
        private const double GrabDistance = 8;
        private const double Padding = 8;

        // Longer recordings become narrower, so that they always fit
        private const double MinimumSeconds = 10;

        private static readonly Cursor trimCursor = new(StandardCursorType.SizeWestEast);

        private Take? take;
        private bool? draggedStart;

        /// <summary>null for the one that is being recorded</summary>
        public Take? Take
        {
            get => take;
            set
            {
                if (take != value) draggedStart = null;
                take = value;
                InvalidateVisual();
            }
        }

        private double Inner => Math.Max(1, Bounds.Width - 2 * Padding);
        private double ToX(double seconds) => Padding + seconds / take!.Length * Inner;

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(canTrim ? Palette.Track : Brushes.Transparent, new Rect(Bounds.Size), 3);
            if (take is null)
            {
                var levels = vm.GetLevels();
                var parts = Math.Max(levels.Count, (int)(MinimumSeconds * TakeRecorder.LevelsPerSecond));
                Draw(context, (first, end) => first >= levels.Count ? null : GetHighest(levels, first, end), parts, _ => Palette.Error);
                return;
            }
            if (take.Length <= 0) return;

            var waveform = vm.GetFile(take).Waveform;
            var isUsed = canTrim || vm.Selected?.Take == take;
            Draw(context, (first, end) =>
            {
                var (low, high) = waveform?.GetRange(first, end) ?? default;
                return Math.Max(-low, high);
            }, take.Length * Waveform.PartsPerSecond, seconds => seconds < take.Start || seconds >= take.End ? Palette.WithAlpha(60) : Palette.SoundAccent, isUsed ? 1 : 0.6);

            if (vm.Playing == take) context.FillRectangle(Palette.Text, new Rect(ToX(vm.PlayPosition) - 0.5, 2, 1, Bounds.Height - 4));
            if (!canTrim) return;
            foreach (var position in new[] { take.Start, take.End }) context.FillRectangle(Palette.Accent, new Rect(ToX(position) - HandleWidth / 2, 0, HandleWidth, Bounds.Height), 1);
        }

        private static float GetHighest(IReadOnlyList<float> levels, int first, int end)
        {
            var result = 0f;
            for (int i = first; i < Math.Min(end, levels.Count); i++) result = Math.Max(result, levels[i]);
            return result;
        }

        /// <param name="getLevel">Of several parts from 0 to 1, null if there is nothing</param>
        private void Draw(DrawingContext context, Func<int, int, float?> getLevel, double parts, Func<double, IBrush> getBrush, double opacity = 1)
        {
            using var _ = context.PushOpacity(opacity);
            var partsPerBar = parts / (Inner / BarDistance);
            for (int i = 0; i * BarDistance < Inner; i++)
            {
                var first = (int)(i * partsPerBar);
                if (getLevel(first, Math.Max(first + 1, (int)((i + 1) * partsPerBar))) is not float level) return;
                // The volume that is heard is not proportional to the samples, speech would look too quiet
                var height = Math.Max(1.5, Math.Min(1, Math.Sqrt(level)) * (Bounds.Height - 6));
                context.FillRectangle(getBrush(i * partsPerBar / Waveform.PartsPerSecond), new Rect(Padding + i * BarDistance, (Bounds.Height - height) / 2, BarWidth, height));
            }
        }

        #region Handles

        private bool? FindHandle(Point position)
        {
            if (!canTrim || take is null || take.Length <= 0) return null;
            var start = Math.Abs(position.X - ToX(take.Start));
            var end = Math.Abs(position.X - ToX(take.End));
            return Math.Min(start, end) > GrabDistance ? null : start < end;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            draggedStart = FindHandle(e.GetPosition(this));
            if (draggedStart is not null) e.Pointer.Capture(this);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var position = e.GetPosition(this);
            if (draggedStart is bool isStart) vm.Trim(take!, isStart, (position.X - Padding) / Inner * take!.Length);
            else Cursor = FindHandle(position) is null ? null : trimCursor;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            CompleteDrag();
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            CompleteDrag();
        }

        private void CompleteDrag()
        {
            if (draggedStart is null) return;
            draggedStart = null;
            vm.CompleteTrim();
        }

        #endregion
    }
}
