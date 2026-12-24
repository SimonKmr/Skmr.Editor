using Avalonia.Controls;

namespace Skmr.Editor.MotionGraphics.UI.Views.Timeline
{
    /// <summary>The names, switches and values to the left of the tracks</summary>
    internal class TimelineHeader : StackPanel
    {
        private readonly ITimeline timeline;

        public TimelineHeader(ITimeline timeline)
        {
            this.timeline = timeline;
            Background = Palette.Background;
        }

        public void Rebuild()
        {
            foreach (var border in Children) ((Border)border).Child = null;
            Children.Clear();
            foreach (var row in timeline.Rows)
            {
                Children.Add(new Border
                {
                    Height = row.Height,
                    BorderBrush = Palette.Border,
                    BorderThickness = new(0, 0, 0, 1),
                    Child = row.Header,
                });
            }
            Refresh();
        }

        /// <summary>Updates the values without creating new controls.</summary>
        public void Refresh()
        {
            foreach (var row in timeline.Rows) row.Refresh();
        }
    }
}
