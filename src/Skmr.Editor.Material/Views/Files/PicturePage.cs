using Avalonia.Controls;
using Avalonia.Markup.Declarative;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>The opened picture</summary>
    public class PicturePage : UserControl, IFilePage
    {
        public FileKind Kind => FileKind.Picture;
        Control IFilePage.Content => this;

        /// <param name="details">null if the program shows the metadata at another place, for example with a <see cref="MetadataPanel"/></param>
        public PicturePage(FilesViewModel vm, FileDetailsViewModel? details = null)
        {
            var header = new FileHeader(vm, details);
            var view = new PictureView(vm);
            view.FormatChanged += () => header.SetDetails(view.Format);
            Background = Palette.Track;
            var content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,1,*"),
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children =
                {
                    header.Row(0).ColSpan(2),
                    view.Row(2).Col(0),
                },
            };
            if (details is not null) content.Children.Add(new DetailsView(details, isBelow: false).Row(2).Col(1));
            Content = content;
        }
    }
}
