using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.UI.Components.Controls;
using System;

namespace Skmr.Editor.UI.Components.Player
{
    /// <summary>The picture of a player, as large as possible, with its problems below. <see cref="PlayerControls"/> can be placed anywhere else.</summary>
    public class PlayerView : UserControl
    {
        private readonly IPlayerPicture picture;
        private readonly SkiaImage image = new();
        private readonly TextBlock error = new()
        {
            FontSize = 12,
            Foreground = Palette.Error,
            TextWrapping = TextWrapping.Wrap,
            Margin = new(8),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        private bool isActive = true;

        /// <summary>A program that shows it only sometimes can switch it off meanwhile, so that nothing is drawn.</summary>
        public bool IsActive
        {
            get => isActive;
            set
            {
                if (isActive == value) return;
                isActive = value;
                image.RequestDraw();
            }
        }

        public PlayerView(IPlayerPicture picture)
        {
            this.picture = picture;
            Content = new Panel
            {
                Background = Palette.Track,
                Children = { new Border { Child = image, Margin = new(8) }, error },
            };
            picture.Changed += image.RequestDraw;
            image.DrawRequested += Draw;
            image.RequestDraw();
        }

        private void Draw()
        {
            if (!isActive) return;
            try
            {
                var size = picture.Size;
                image.IsVisible = size is not null;
                if (size is not null) image.Draw(size.Value, picture.Draw);
                error.Text = picture.Error;
            }
            catch (Exception e)
            {
                error.Text = e.Message;
            }
        }
    }
}
