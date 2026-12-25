using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Threading;
using System;

namespace Skmr.Editor.UI.Components.Timeline
{
    /// <summary>The window with the content of a <see cref="TimelineHover"/></summary>
    internal class HoverWindow : Popup
    {
        private const double Distance = 14;

        // Nothing flickers while the mouse only crosses the timeline
        private readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(200) };
        private readonly Border border = new()
        {
            Background = Palette.Popup,
            BorderBrush = Palette.Groove,
            BorderThickness = new(1),
            CornerRadius = new(4),
            Padding = new(12, 10),
            // The mouse stays above the timeline
            IsHitTestVisible = false,
        };

        public HoverWindow(Control target)
        {
            PlacementTarget = target;
            Placement = PlacementMode.AnchorAndGravity;
            PlacementAnchor = PopupAnchor.TopRight;
            PlacementGravity = PopupGravity.BottomRight;
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipX | PopupPositionerConstraintAdjustment.SlideX | PopupPositionerConstraintAdjustment.SlideY;
            ShouldUseOverlayLayer = true;
            Child = border;
            delay.Tick += (_, _) =>
            {
                delay.Stop();
                IsOpen = true;
            };
        }

        /// <param name="x">Of the line, relative to the target</param>
        public void Show(Control content, double x)
        {
            border.Child = content;
            PlacementRect = new Rect(x - Distance, 0, 2 * Distance, 1);
            if (!IsOpen && !delay.IsEnabled) delay.Start();
        }

        public void Hide()
        {
            delay.Stop();
            IsOpen = false;
            border.Child = null;
        }
    }
}
