using Avalonia.Controls;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>The metadata as a part of a page that can be hidden</summary>
    public class DetailsView : Border
    {
        /// <param name="isBelow">Whether it is below the page and as wide as it, or at the right side of a picture</param>
        public DetailsView(FileDetailsViewModel vm, bool isBelow)
        {
            BorderBrush = Palette.Border;
            BorderThickness = isBelow ? new(0, 1, 0, 0) : new(1, 0, 0, 0);
            if (isBelow) Height = 240;
            else Width = MetadataPanel.MinimumWidth;
            Child = new MetadataPanel(vm);
            void Update() => IsVisible = vm.IsVisible;
            vm.VisibilityChanged += Update;
            Update();
        }

        /// <summary>Shows or hides the details of all pages.</summary>
        public static Button CreateButton(FileDetailsViewModel vm)
        {
            var button = Palette.CreateButton("Details", "When and with what the file was recorded", vm.Toggle);
            button.Background = Palette.Item;
            void Update() => Palette.SetAccent(button, vm.IsVisible);
            vm.VisibilityChanged += Update;
            Update();
            return button;
        }
    }
}
