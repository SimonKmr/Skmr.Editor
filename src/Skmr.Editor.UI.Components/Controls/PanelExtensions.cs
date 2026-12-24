using Avalonia.Controls;

namespace Skmr.Editor.UI.Components.Controls
{
    public static class PanelExtensions
    {
        public static T With<T>(this T panel, params Control[] children) where T : Panel
        {
            panel.Children.AddRange(children);
            return panel;
        }
    }
}
