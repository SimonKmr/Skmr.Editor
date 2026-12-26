using Avalonia.Media.Imaging;
using SkiaSharp;
using Skmr.Editor.Engine.Video;
using Skmr.Editor.Material.Files;
using System;
using System.IO;

namespace Skmr.Editor.Material.Videos
{
    /// <summary>What lists show about a video or a picture. It is remembered, because opening and decoding many files takes long.</summary>
    /// <param name="Thumbnail">null if the video can not be decoded</param>
    /// <param name="FrameRate">0 for pictures, as well as the duration</param>
    public record Preview(Bitmap? Thumbnail, int Width, int Height, double FrameRate, TimeSpan Duration)
    {
        // About 10 to 130 kB for each file, depending on the height
        private static readonly LocalCache cache = new("Previews", ".preview", 1, 500_000_000);

        /// <inheritdoc cref="VideoFile.Open"/>
        public static Preview LoadVideo(string path, int height = Videos.Thumbnail.StandardHeight) => Load(path, $"{height}", () =>
        {
            var file = VideoFile.Open(path);
            return new(Videos.Thumbnail.Create(file, height), file.Width, file.Height, file.FrameRate, file.Duration);
        });

        // With the folder, because pictures that are not compressed often have the same size
        /// <exception cref="FileNotFoundException"/>
        /// <exception cref="InvalidDataException"/>
        public static Preview LoadPicture(string path, int height = Videos.Thumbnail.StandardHeight) => Load(path, $"{height}|{Path.GetFullPath(path)}", () =>
        {
            if (!File.Exists(path)) throw new FileNotFoundException("The file does not exist");
            using var image = SKImage.FromEncodedData(path) ?? throw new InvalidDataException("The picture can not be read");
            return new(Videos.Thumbnail.Create(image, height), image.Width, image.Height, 0, default);
        });

        private static Preview Load(string path, string detail, Func<Preview> create)
        {
            var entry = cache.GetEntry(path, detail);
            if (entry is not null && cache.TryRead(entry) is { } data && TryRead(data) is { } known) return known;

            var result = create();
            // It can have changed meanwhile, for example because it is still being recorded
            if (result.Thumbnail is not null && entry is not null && entry == cache.GetEntry(path, detail)) cache.TrySave(entry, result.Save());
            return result;
        }

        private byte[] Save()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(Width);
            writer.Write(Height);
            writer.Write(FrameRate);
            writer.Write(Duration.Ticks);
            var picture = Videos.Thumbnail.Encode(Thumbnail!);
            writer.Write(picture.Length);
            writer.Write(picture);
            return stream.ToArray();
        }

        // null if it is damaged
        private static Preview? TryRead(byte[] data)
        {
            try
            {
                using var stream = new MemoryStream(data);
                using var reader = new BinaryReader(stream);
                var (width, height, frameRate, duration) = (reader.ReadInt32(), reader.ReadInt32(), reader.ReadDouble(), new TimeSpan(reader.ReadInt64()));
                if (width <= 0 || height <= 0 || !(frameRate >= 0) || duration < TimeSpan.Zero) return null;
                var length = reader.ReadInt32();
                // The decoder accepts a picture without its end
                if (length != stream.Length - stream.Position) return null;
                // Its own stream, the decoder goes back to the beginning
                using var picture = new MemoryStream(data, (int)stream.Position, length);
                return new(new Bitmap(picture), width, height, frameRate, duration);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
