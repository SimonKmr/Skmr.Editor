using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Views.Files
{
    /// <summary>The opened picture</summary>
    internal class PicturePage : UserControl, IFilePage
    {
        // Larger ones only take more memory
        private const int MaximumWidth = 2560;

        private readonly FilesViewModel vm;
        private readonly FileHeader header;
        private readonly Image image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new(8) };
        private readonly TextBlock error = new() { FontSize = 12, Foreground = Palette.Error, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        public FileKind Kind => FileKind.Picture;
        Control IFilePage.Content => this;

        public PicturePage(FilesViewModel vm, FileDetailsViewModel details)
        {
            this.vm = vm;
            header = new FileHeader(vm, details);
            Background = Palette.Track;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,1,*"),
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children =
                {
                    header.Row(0).ColSpan(2),
                    new Panel { Children = { image, error } }.Row(2).Col(0),
                    new DetailsView(details, isBelow: false).Row(2).Col(1),
                },
            };
            vm.OpenedChanged += Load;
        }

        private async void Load()
        {
            var old = image.Source as Bitmap;
            image.Source = null;
            old?.Dispose();
            error.Text = null;
            if (vm.Opened is not { Kind: FileKind.Picture } file) return;

            header.SetDetails(null);
            try
            {
                var (bitmap, width, height) = await Task.Run(() => Read(file.Path));
                // Another one was opened in the meantime
                if (vm.Opened != file)
                {
                    bitmap.Dispose();
                    return;
                }
                image.Source = bitmap;
                header.SetDetails($"{width} × {height}, {PanelParts.GetSize(file.Path)}");
            }
            catch (Exception e)
            {
                if (vm.Opened == file) error.Text = e is IOException or UnauthorizedAccessException ? e.Message : "The picture can not be read";
            }
        }

        private static (Bitmap, int, int) Read(string path)
        {
            using var stream = File.OpenRead(path);
            using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException();
            var size = codec.Info;
            using var data = File.OpenRead(path);
            return (size.Width > MaximumWidth ? Bitmap.DecodeToWidth(data, MaximumWidth) : new Bitmap(data), size.Width, size.Height);
        }
    }
}
