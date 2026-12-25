using Skmr.Editor.Data.Notes;
using System;
using System.IO;

namespace Skmr.Editor.Material.Views.Timeline.Notes
{
    public static class NoteTexts
    {
        public static string GetTime(TimeNote note) => note.End is TimeSpan end ? $"{Format(note.Start)} – {Format(end)}" : Format(note.Start);

        /// <param name="path">Of its file</param>
        /// <returns>Several lines</returns>
        public static string GetDescription(string path, TimeNote note) => $"{note.Name}\n{Path.GetFileName(path)}, {GetTime(note)}{(note.Text == "" ? "" : "\n" + note.Text)}";

        private static string Format(TimeSpan time)
        {
            // Rounded like the playhead
            time = TimeSpan.FromSeconds(Math.Round(time.TotalSeconds, 1));
            return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss\\.f}" : $"{(int)time.TotalMinutes}:{time:ss\\.f}";
        }
    }
}
