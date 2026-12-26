using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components.Timeline;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.Material.Views.Timeline.Videos
{
    /// <summary>A value of the analysis as a curve. Its highest value reaches the upper end of the row.</summary>
    public class GraphRow : ITimelineRow
    {
        private const double Padding = 6;

        // Values that are drawn together, with fewer of them all are visible
        private const int FarStep = 4;

        private readonly VideoViewModel video;
        private readonly AnalysisTrack track;
        private readonly TextBlock value;
        private readonly Func<TimeSpan> getTime;
        private readonly bool isRule;
        private readonly IBrush line;
        private readonly IReadOnlyList<(string Name, float Value)> limits;

        // The shown values, the limits are always visible
        private readonly float minimum, range;

        public double Height { get; init; } = 72;
        public Control Header { get; }

        /// <summary>As it is written in a rule file</summary>
        public string Name { get; }

        /// <param name="getTime">Where the playhead is, null for the one of the video</param>
        /// <param name="isRule">The track is defined in the rules, otherwise it is measured</param>
        /// <param name="limits">Shown as lines</param>
        /// <param name="title">Instead of <see cref="Name"/>, which is only explained then</param>
        /// <param name="detail">Shown before the most important values</param>
        public GraphRow(VideoViewModel video, AnalysisTrack track, Func<TimeSpan>? getTime = null, bool isRule = false, IReadOnlyList<(string Name, float Value)>? limits = null,
            string? title = null, string? detail = null)
        {
            this.isRule = isRule;
            this.limits = limits ?? [];
            minimum = Math.Min(track.Minimum, this.limits.Select(x => x.Value).DefaultIfEmpty(0).Min());
            range = Math.Max(Math.Max(track.Maximum, this.limits.Select(x => x.Value).DefaultIfEmpty(0).Max()) - minimum, float.Epsilon);
            line = isRule ? Palette.GraphicAccent : Palette.Accent;
            this.getTime = getTime ?? (() => video.Time);
            this.video = video;
            this.track = track;

            value = new TextBlock { FontSize = 14, Foreground = line, VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0) };
            ToolTip.SetTip(value, "At the playhead");
            DockPanel.SetDock(value, Dock.Right);

            Name = GetName(track, isRule);
            var name = new TextBlock { Text = title ?? Name, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis };
            if (title is not null) ToolTip.SetTip(name, $"{Name} in the rules of the director");
            Header = new DockPanel
            {
                // The whole area reacts to the mouse
                Background = Brushes.Transparent,
                Children =
                {
                    value,
                    new StackPanel
                    {
                        Spacing = 3,
                        Margin = new(8, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            name,
                            new TextBlock { Text = detail is null ? GetDescription(track, isRule) : $"{detail}: {GetDescription(track, isRule)}", FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                },
            };
        }

        /// <summary>As it is written in a rule file</summary>
        public static string GetName(AnalysisTrack track, bool isRule) => isRule ? track.Info.Name : track.Info.Expression;

        /// <returns>The most important values of the whole video</returns>
        public static string GetDescription(AnalysisTrack track, bool isRule = false)
            => track.Values.All(x => x is null) ? isRule ? "No values" : "Could not be measured"
            : track.Info.Kind == DataKind.Tag ? "The whole video"
            : track.Info.Kind == DataKind.Marker ? track.Values.Count(x => x > 0) is var count && count == 1 ? "In 1 picture" : $"In {count} pictures"
            : track.Info.Kind == DataKind.Segment ? $"In {track.Share.ToString("P0", CultureInfo.InvariantCulture)} of the pictures"
            : track.Info.Kind != DataKind.Feature ? $"Average {Format(track.Average)}, highest {Format(track.Maximum)}"
            : track.Maximum == 0 ? "Not found"
            : $"In {track.Share.ToString("P0", CultureInfo.InvariantCulture)} of the pictures, up to {Format(track.Maximum)}";

        private static string Format(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

        public void Refresh() => value.Text = video.GetFrameIndex(getTime()) is >= 0 and var index && track.Values[index] is float current ? Format(current) : "–";

        public void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            if (video.Analysis is not { Frames.Count: > 0 } analysis || area.Width <= 0) return;

            double GetY(float x) => this.GetY(area, x);
            var zero = GetY(0);

            context.DrawLine(new Pen(Palette.WithAlpha(25)), new Point(0, zero), new Point(area.Width, zero));
            // The same for the whole video, so that nothing changes while it is scrolled
            var length = analysis.Frames[^1].Time - analysis.Frames[0].Time;
            var step = length <= TimeSpan.Zero ? 1 : ZoomLevels<ValueRange>.GetStep(analysis.Frames.Count / (length.TotalSeconds * VideoViewModel.PositionsPerSecond * scale.PixelsPerFrame));
            var isFar = step >= FarStep;
            if (isFar)
            {
                using var opacity = context.PushOpacity(0.35);
                foreach (var shape in GetRanges(analysis, area.Width, scale, step, GetY)) context.DrawGeometry(line, null, CreateGeometry(shape, true));
            }
            foreach (var points in isFar ? GetSummary(analysis, area.Width, scale, step, GetY) : GetLines(analysis, area.Width, scale, GetY))
            {
                using (context.PushOpacity(0.24)) context.DrawGeometry(line, null, CreateGeometry([new(points[0].X, zero), .. points, new(points[^1].X, zero)], true));
                context.DrawGeometry(null, new Pen(line, 1.5, lineJoin: PenLineJoin.Round), CreateGeometry(points, false));
            }
            foreach (var limit in limits)
            {
                var y = Math.Round(GetY(limit.Value)) + 0.5;
                context.DrawLine(new Pen(Palette.Snap, 1, new DashStyle([4, 4], 0)), new Point(0, y), new Point(area.Width, y));
                var text = new FormattedText(limit.Name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, Palette.Snap);
                context.DrawText(text, new Point(area.Width - text.Width - 8, y - text.Height - 1 >= area.Top ? y - text.Height - 1 : y + 1));
            }
        }

        private double GetY(Rect area, float x) => area.Bottom - Padding - (x - minimum) / range * (area.Height - 2 * Padding);

        // Numbers of features, notes and conditions stay the same until the next picture
        private bool IsStep => track.Info.Kind != DataKind.Measurement || isRule;

        /// <summary>Marks the curve at one place.</summary>
        /// <param name="x">Like the position of the mouse</param>
        public void DrawPoint(DrawingContext context, Rect area, TimelineScale scale, double x)
        {
            var time = scale.ToFrame(x) / VideoViewModel.PositionsPerSecond;
            if (video.Analysis is not { } analysis || video.GetFrameIndex(TimeSpan.FromSeconds(time)) is not (>= 0 and var index) || track.Values[index] is not float current) return;
            if (!IsStep && index + 1 < analysis.Frames.Count && track.Values[index + 1] is float next)
            {
                var (start, end) = (analysis.Frames[index].Time.TotalSeconds, analysis.Frames[index + 1].Time.TotalSeconds);
                if (end > start) current += (next - current) * (float)Math.Clamp((time - start) / (end - start), 0, 1);
            }
            context.DrawEllipse(Palette.Text, new Pen(line, 2), new Point(x, GetY(area, current)), 4, 4);
        }

        #region From far away

        // Without unknown values between them
        private IEnumerable<List<(double Left, double Right, ValueRange Range)>> GetParts(VideoAnalysis analysis, double width, TimelineScale scale, int step)
        {
            var parts = new List<(double, double, ValueRange)>();
            var count = analysis.Frames.Count;
            // One more at both sides, so that lines between them reach the border
            var isOutside = false;
            for (int first = Math.Max(0, GetFirst(scale) / step - 1) * step; first < count && !isOutside; first += step)
            {
                var end = Math.Min(first + step, count);
                var left = GetX(analysis, scale, first);
                isOutside = left > width;
                if (track.GetRange(first, end) is { } range) parts.Add((left, GetX(analysis, scale, Math.Min(end, count - 1)), range));
                else if (parts.Count > 0)
                {
                    yield return parts;
                    parts = [];
                }
            }
            if (parts.Count > 0) yield return parts;
        }

        // From the lowest to the highest value, so that no peak is lost
        private IEnumerable<List<Point>> GetRanges(VideoAnalysis analysis, double width, TimelineScale scale, int step, Func<float, double> getY)
        {
            foreach (var parts in GetParts(analysis, width, scale, step))
            {
                yield return
                [
                    .. parts.SelectMany(x => new Point[] { new(x.Left, getY(x.Range.High)), new(x.Right, getY(x.Range.High)) }),
                    .. parts.AsEnumerable().Reverse().SelectMany(x => new Point[] { new(x.Right, getY(x.Range.Low)), new(x.Left, getY(x.Range.Low)) }),
                ];
            }
        }

        // The average is calmer with several pixels for each part. What is only found in a few pictures would not be visible in it
        private IEnumerable<List<Point>> GetSummary(VideoAnalysis analysis, double width, TimelineScale scale, int step, Func<float, double> getY)
        {
            foreach (var parts in GetParts(analysis, width, scale, IsStep && !isRule ? step : step * 4))
            {
                yield return IsStep && !isRule ? [.. parts.SelectMany(x => new Point[] { new(x.Left, getY(x.Range.High)), new(x.Right, getY(x.Range.High)) })]
                    // To both ends
                    : [new(parts[0].Left, getY(parts[0].Range.Average)), .. parts.Select(x => new Point((x.Left + x.Right) / 2, getY(x.Range.Average))), new(parts[^1].Right, getY(parts[^1].Range.Average))];
            }
        }

        #endregion

        // The one that is visible at the left border
        private int GetFirst(TimelineScale scale) => Math.Max(0, video.GetFrameIndex(TimeSpan.FromSeconds(Math.Max(0, scale.ToFrame(0)) / VideoViewModel.PositionsPerSecond)));

        private static double GetX(VideoAnalysis analysis, TimelineScale scale, int index) => scale.ToX(analysis.Frames[index].Time.TotalSeconds * VideoViewModel.PositionsPerSecond);

        // One line for every part without unknown values. Where several values share a pixel, only the lowest and
        // the highest are drawn, so that no peak is lost.
        private List<List<Point>> GetLines(VideoAnalysis analysis, double width, TimelineScale scale, Func<float, double> getY)
        {
            var lines = new List<List<Point>>();
            List<Point>? line = null;
            var isStep = IsStep;
            double lastX = 0, lastY = 0;
            (double X, double Low, double High)? column = null;

            void Complete()
            {
                if (column is not { } x) return;
                line!.Add(new Point(x.X, x.Low));
                if (x.High != x.Low) line.Add(new Point(x.X, x.High));
                // The line leaves the column where its last value is
                if (lastY != x.High) line.Add(new Point(x.X, lastY));
                column = null;
            }

            // One more at both sides, so that the line reaches the border
            for (int i = GetFirst(scale); i < analysis.Frames.Count; i++)
            {
                var x = Math.Round(GetX(analysis, scale, i) * 2) / 2;
                if (track.Values[i] is not float current)
                {
                    Complete();
                    line = null;
                    continue;
                }

                var y = getY(current);
                if (line is null) lines.Add(line = []);
                if (column is { } same && same.X == x)
                {
                    column = (x, Math.Max(same.Low, y), Math.Min(same.High, y));
                }
                else
                {
                    var isConnected = column is not null;
                    Complete();
                    if (isStep && isConnected && y != lastY) line.Add(new Point(x, lastY));
                    column = (x, y, y);
                }
                (lastX, lastY) = (x, y);
                if (x > width) break;
            }
            Complete();
            return lines;
        }

        private static StreamGeometry CreateGeometry(IReadOnlyList<Point> points, bool isFilled)
        {
            var geometry = new StreamGeometry();
            using var g = geometry.Open();
            g.BeginFigure(points[0], isFilled);
            for (int i = 1; i < points.Count; i++) g.LineTo(points[i]);
            g.EndFigure(isFilled);
            return geometry;
        }
    }
}
