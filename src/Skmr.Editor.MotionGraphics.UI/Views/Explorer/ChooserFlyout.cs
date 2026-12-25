using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System;

namespace Skmr.Editor.MotionGraphics.UI.Views.Explorer
{
    /// <summary>Closes as soon as something was chosen in it.</summary>
    internal class ChooserFlyout : Flyout
    {
        private static readonly TimeSpan doubleClickTime = TimeSpan.FromMilliseconds(500);

        /// <summary>Closes it. The second click of a double click does not reach what is behind it.</summary>
        public void Complete()
        {
            if (Target is not null && TopLevel.GetTopLevel(Target) is TopLevel window)
            {
                static void Ignore(object? sender, PointerPressedEventArgs e) => e.Handled = true;
                window.AddHandler(InputElement.PointerPressedEvent, Ignore, RoutingStrategies.Tunnel);
                DispatcherTimer.RunOnce(() => window.RemoveHandler(InputElement.PointerPressedEvent, Ignore), doubleClickTime);
            }
            Hide();
        }
    }
}
