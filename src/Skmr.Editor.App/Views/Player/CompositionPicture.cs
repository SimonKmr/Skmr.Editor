using Avalonia;
using SkiaSharp;
using Skmr.Editor.App.Videos;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Element;
using Skmr.Editor.UI.Components.Player;
using System;

namespace Skmr.Editor.App.Views.Player
{
    /// <summary>The current frame of the composition</summary>
    internal class CompositionPicture : IPlayerPicture
    {
        private readonly DocumentViewModel document;
        private readonly PlaybackViewModel playback;
        private readonly RenderCacheViewModel? cache;
        private readonly PreviewVideos videos = new();

        public PixelSize? Size => new(document.Project.Width, document.Project.Height);
        public string? Error => videos.Error ?? playback.SoundError ?? cache?.Error;

        public event Action? Changed;

        /// <param name="cache">null if every frame has to be drawn</param>
        public CompositionPicture(DocumentViewModel document, PlaybackViewModel playback, RenderCacheViewModel? cache = null)
        {
            (this.document, this.playback, this.cache) = (document, playback, cache);
            document.Changed += change =>
            {
                if (change != Change.Selection) Changed?.Invoke();
            };
            playback.SoundErrorChanged += () => Changed?.Invoke();
            string? cacheError = null;
            if (cache is not null) cache.Changed += () =>
            {
                if (cache.Error == cacheError) return;
                cacheError = cache.Error;
                Changed?.Invoke();
            };
            videos.Loaded += () => Changed?.Invoke();
        }

        public void Draw(SKCanvas canvas)
        {
            videos.Prepare();
            if (DrawCached(canvas)) return;
            document.Project.CreateSequence(videos.Context).DrawOn(playback.CurrentFrame, canvas);

            // Like in the exported video, which has no transparency
            canvas.DrawColor(SKColors.Black, SKBlendMode.DstOver);
        }

        private bool DrawCached(SKCanvas canvas)
        {
            if (cache?.GetPicture(playback.CurrentFrame) is not byte[] data) return false;
            using var picture = SKBitmap.Decode(data);
            if (picture is null) return false;
            var project = document.Project;
            // It can be smaller than the video
            using var paint = new SKPaint { FilterQuality = picture.Width == project.Width ? SKFilterQuality.None : SKFilterQuality.Medium };
            canvas.DrawBitmap(picture, SKRect.Create(project.Width, project.Height), paint);
            return true;
        }
    }
}
