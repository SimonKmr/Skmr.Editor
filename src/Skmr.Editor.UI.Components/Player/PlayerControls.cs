using Avalonia.Controls;
using Avalonia.Layout;

namespace Skmr.Editor.UI.Components.Player
{
    /// <summary>The buttons for playing and for moving the playhead. The keys belong to the program, because several panels can use the same ones.</summary>
    public class PlayerControls : UserControl
    {
        public PlayerControls(IPlayback playback)
        {
            var play = Palette.CreateButton("", "Play or stop (Space)", playback.TogglePlaying);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    Palette.CreateButton("|◀", "Beginning (Home)", playback.GoToStart),
                    Palette.CreateButton("◀|", playback.PreviousName, playback.GoToPrevious),
                    play,
                    Palette.CreateButton("|▶", playback.NextName, playback.GoToNext),
                    Palette.CreateButton("▶|", "End (End)", playback.GoToEnd),
                },
            };
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Center;
            Content = buttons;

            void Update()
            {
                play.Content = playback.IsPlaying ? "■" : "▶";
                buttons.IsEnabled = playback.CanPlay;
            }
            playback.StateChanged += Update;
            Update();
        }
    }
}
