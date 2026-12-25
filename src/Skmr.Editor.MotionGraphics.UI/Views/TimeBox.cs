using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using System;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Edits a time as hours, minutes, seconds and frames. The first ones can be left out.</summary>
    internal class TimeBox : TextBox
    {
        private int frames;
        private int fps = 1;
        private bool isApplying;

        protected override Type StyleKeyOverride => typeof(TextBox);

        /// <summary>Another time was entered</summary>
        public event Action<int>? Completed;

        public TimeBox()
        {
            FontSize = 11;
            MinHeight = 0;
            Height = 22;
            Width = 84;
            Padding = new(5, 1);
            VerticalContentAlignment = VerticalAlignment.Center;
            LostFocus += (_, _) => Apply();
        }

        public void Show(int newFrames, int newFps)
        {
            // What the user is typing stays, but an old value would be applied when the focus is lost
            var isEdited = IsFocused && Text != Format(frames, fps);
            (frames, fps) = (newFrames, newFps);
            if (!isEdited) Text = Format(frames, fps);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                if (e.Key == Key.Escape) Text = Format(frames, fps);
                Apply();
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        private void Apply()
        {
            // It can also lose the focus because of the change
            if (isApplying) return;
            isApplying = true;
            if (Parse(Text ?? "", fps) is int value && value != frames) Completed?.Invoke(value);
            // What was possible of it, or the old one if it was not a time
            Text = Format(frames, fps);
            isApplying = false;
        }

        public static string Format(int frames, int fps)
        {
            var seconds = frames / fps;
            return $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}:{frames % fps:00}";
        }

        /// <returns>null if it is not a time</returns>
        public static int? Parse(string text, int fps)
        {
            var parts = text.Split(':').Select(x => int.TryParse(x.Trim(), out var part) && part >= 0 ? (long?)part : null).ToArray();
            if (parts.Length > 4 || parts.Contains(null)) return null;
            long seconds = 0;
            foreach (var part in parts[..^1]) seconds = seconds * 60 + part!.Value;
            return (int)Math.Min(int.MaxValue / 2, seconds * fps + parts[^1]!.Value);
        }
    }
}
