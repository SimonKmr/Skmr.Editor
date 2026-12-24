using Skmr.Editor.MotionGraphics.UI.ViewModels;
using System;
using System.Globalization;

namespace Skmr.Editor.MotionGraphics.UI.Views.Videos
{
    /// <summary>Descriptions of a video, for the list and its page</summary>
    internal static class VideoTexts
    {
        public static string GetFormat(VideoInfo info)
            => string.Create(CultureInfo.InvariantCulture, $"{info.Width} × {info.Height}, {info.FrameRate:0.##} fps, {GetDuration(info.Duration)}");

        private static string GetDuration(TimeSpan duration)
        {
            var seconds = (int)Math.Round(duration.TotalSeconds);
            return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
        }

        public static string GetState(VideoViewModel video) => video.State switch
        {
            AnalysisState.Waiting => "Waiting for the analysis",
            AnalysisState.Running => string.Create(CultureInfo.InvariantCulture, $"Analyzing, {video.Progress * 100:0} %"),
            _ => video.AnalysisError ?? (video.Analysis is not null ? "Analyzed" : video.Info is not null ? "Not analyzed yet" : ""),
        };
    }
}
