using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>The opened file if it is a picture, otherwise it is empty</summary>
    public class PictureView : Panel
    {
        // Larger ones only take more memory
        private const int MaximumWidth = 2560;

        private readonly FilesViewModel vm;
        private readonly Image image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new(8) };
        private readonly TextBlock error = new() { FontSize = 12, Foreground = Palette.Error, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        /// <summary>For the user, null as long as it is not known</summary>
        public string? Format { get; private set; }
        public event Action? FormatChanged;

        public PictureView(FilesViewModel vm)
        {
            this.vm = vm;
            Children.AddRange([image, error]);
            vm.OpenedChanged += Load;
            Load();
        }

        private void SetFormat(string? format)
        {
            Format = format;
            FormatChanged?.Invoke();
        }

        private async void Load()
        {
            var old = image.Source as Bitmap;
            image.Source = null;
            old?.Dispose();
            error.Text = null;
            if (vm.Opened is not { Kind: FileKind.Picture } file) return;

            SetFormat(null);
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
                SetFormat($"{width} × {height}, {FileDetails.GetSize(file.Path)}");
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
