using Avalonia;
using Avalonia.Media;

namespace Skmr.Editor.Material.Views.Timeline.Notes
{
    /// <summary>Shows where a marker is</summary>
    public static class MarkerFlag
    {
        public const double Width = 11;

        /// <param name="point">The upper end of its line</param>
        public static void Draw(DrawingContext context, Point point, IBrush color)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(point, true);
                g.LineTo(point + new Point(Width, 0));
                g.LineTo(point + new Point(Width - 3, 4));
                g.LineTo(point + new Point(Width, 8));
                g.LineTo(point + new Point(0, 8));
                g.EndFigure(true);
            }
            context.DrawGeometry(color, null, geometry);
        }
    }
}
