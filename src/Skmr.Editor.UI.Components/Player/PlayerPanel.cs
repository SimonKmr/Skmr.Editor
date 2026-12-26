using Avalonia.Controls;
using Avalonia.Markup.Declarative;

namespace Skmr.Editor.UI.Components.Player
{
    /// <summary>A complete player: the picture, and the buttons below it</summary>
    public class PlayerPanel : UserControl
    {
        private readonly PlayerView view;

        /// <inheritdoc cref="PlayerView.IsActive"/>
        public bool IsActive { get => view.IsActive; set => view.IsActive = value; }

        public PlayerPanel(IPlayerPicture picture, IPlayback playback)
        {
            view = new PlayerView(picture);
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("*,Auto"),
                Children =
                {
                    view.Row(0),
                    new Border { Background = Palette.Background, Padding = new(0, 4), Child = new PlayerControls(playback) }.Row(1),
                },
            };
        }
    }
}
