using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline.Videos
{
    /// <summary>A value of the analysis as a curve. Its highest value reaches the upper end of the row.</summary>
    internal class GraphRow : ITimelineRow
    {
        private const double Padding = 6;

        private readonly VideoViewModel video;
        private readonly AnalysisTrack track;
        private readonly TextBlock value;
        private readonly Func<int> getPosition;

        public double Height => 72;
        public Control Header { get; }

        /// <param name="getPosition">Where the playhead is, null for the one of the video</param>
        public GraphRow(VideoViewModel video, AnalysisTrack track, Func<int>? getPosition = null)
        {
            this.getPosition = getPosition ?? (() => video.Position);
            this.video = video;
            this.track = track;

            value = new TextBlock { FontSize = 14, Foreground = Palette.Accent, VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0) };
            ToolTip.SetTip(value, "At the playhead");
            DockPanel.SetDock(value, Dock.Right);

            var isFeature = track.Info.Kind == DataKind.Feature;
            // As it is written in a rule file
            var name = isFeature ? $"count({track.Info.FullName})" : track.Info.FullName;
            var description = !isFeature ? $"Average {Format(track.Average)}, highest {Format(track.Maximum)}"
                : track.Maximum == 0 ? "Not found"
                : $"In {track.Share.ToString("P0", CultureInfo.InvariantCulture)} of the pictures, up to {Format(track.Maximum)}";
            Header = new DockPanel
            {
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
                            new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis },
                            new TextBlock { Text = description, FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                },
            };
        }

        private static string Format(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

        public void Refresh() => value.Text = video.GetFrameIndex(getPosition()) is >= 0 and var index && track.Values[index] is float current ? Format(current) : "–";

        public void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            if (video.Analysis is null || area.Width <= 0) return;

            var range = Math.Max(track.Maximum - track.Minimum, float.Epsilon);
            double GetY(float x) => area.Bottom - Padding - (x - track.Minimum) / range * (area.Height - 2 * Padding);
            var zero = GetY(0);

            context.DrawLine(new Pen(Palette.WithAlpha(25)), new Point(0, zero), new Point(area.Width, zero));
            foreach (var line in GetLines(video.Analysis, area.Width, scale, GetY))
            {
                context.DrawGeometry(Palette.Graph, null, CreateGeometry([new(line[0].X, zero), .. line, new(line[^1].X, zero)], true));
                context.DrawGeometry(null, new Pen(Palette.Accent, 1.5, lineJoin: PenLineJoin.Round), CreateGeometry(line, false));
            }
        }

        // One line for every part without unknown values. Where several values share a pixel, only the lowest and
        // the highest are drawn, so that no peak is lost and long videos stay fast.
        private List<List<Point>> GetLines(VideoAnalysis analysis, double width, TimelineScale scale, Func<float, double> getY)
        {
            var lines = new List<List<Point>>();
            List<Point>? line = null;
            var isStep = track.Info.Kind == DataKind.Feature;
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

            for (int i = 0; i < analysis.Frames.Count; i++)
            {
                // One more at both sides, so that the line reaches the border
                if (i + 1 < analysis.Frames.Count && GetX(i + 1) < 0) continue;
                var x = Math.Round(GetX(i) * 2) / 2;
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
                    // The number of features stays the same until the next picture
                    if (isStep && isConnected && y != lastY) line.Add(new Point(x, lastY));
                    column = (x, y, y);
                }
                (lastX, lastY) = (x, y);
                if (x > width) break;
            }
            Complete();
            return lines;

            double GetX(int index) => scale.ToX(analysis.Frames[index].Time.TotalSeconds * VideoViewModel.PositionsPerSecond);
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
