using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.App.Directing;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.UI.Components.Timeline;
using Skmr.Editor.UI.Components;
using System.Collections.Generic;
using System.Globalization;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>What a rule found in a video. Without an analysis or rules it is the whole video.</summary>
    internal class SceneRow : ITimelineRow
    {
        private readonly VideoViewModel video;
        private readonly IReadOnlyList<RuleScene> scenes;
        private readonly string? hint;

        public double Height => 30;
        public Control Header { get; }

        /// <summary>Its name in the rules, null for the whole video</summary>
        public string? Scene { get; }

        /// <param name="scenes">Empty for the whole video if nothing is known about it</param>
        public SceneRow(VideoViewModel video, string name, IReadOnlyList<RuleScene> scenes, bool isKnown = true)
        {
            (this.video, this.scenes) = (video, scenes);
            if (isKnown) Scene = name;
            else hint = "Everything can be used, there are no rules for scenes";
            Header = new TextBlock
            {
                Text = name,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = Palette.Text,
                Margin = new(8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTip.SetTip(Header, isKnown ? "Found by the rules, gaps are only filled with these parts" : "Gaps can be filled with every part of the video");
        }

        public void Refresh() { }

        public void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            if (hint is not null)
            {
                DrawBar(context, area, scale, new(0, video.Length / (double)VideoViewModel.PositionsPerSecond), true,
                    video.Analysis is not null ? hint : video.State == AnalysisState.None ? "Not analyzed yet, the whole video can be used" : VideoTexts.GetState(video));
                return;
            }
            if (scenes.Count == 0)
            {
                var text = CreateText("Nothing found");
                context.DrawText(text, new Point(5, area.Center.Y - text.Height / 2));
            }
            for (int i = 0; i < scenes.Count; i++) DrawBar(context, area, scale, scenes[i].Shot, scenes[i].IsInFilm, (i + 1).ToString(CultureInfo.InvariantCulture));
        }

        private static FormattedText CreateText(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, Palette.Text);

        private static void DrawBar(DrawingContext context, Rect area, TimelineScale scale, Shot shot, bool isUsed, string name)
        {
            var left = scale.ToX(shot.Start * VideoViewModel.PositionsPerSecond);
            var bar = new Rect(left, area.Top + 3, System.Math.Max(2, scale.ToX(shot.End * VideoViewModel.PositionsPerSecond) - left - 1), area.Height - 7);
            if (bar.Right < 0 || bar.Left > area.Width) return;
            context.DrawRectangle(isUsed ? Palette.Graphic : Palette.Groove, null, bar, 3, 3);
            if (bar.Width < 24) return;
            var text = CreateText(name);
            using var clip = context.PushClip(bar);
            context.DrawText(text, new Point(System.Math.Max(0, bar.Left) + 5, bar.Center.Y - text.Height / 2));
        }
    }
}
