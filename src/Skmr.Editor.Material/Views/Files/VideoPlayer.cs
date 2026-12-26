using Avalonia;
using SkiaSharp;
using Skmr.Editor.Material.Videos;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components.Player;
using System;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>The selected video at its playhead, for <see cref="PlayerView"/> and <see cref="PlayerControls"/></summary>
    public class VideoPlayer : IPlayerPicture, IPlayback
    {
        private readonly VideosViewModel vm;
        private BackgroundVideoSource? source;
        private VideoInfo? sourceInfo;

        /// <summary>Draws something on the picture, in its pixels. <see cref="Redraw"/> has to be called when it changed.</summary>
        public Action<SKCanvas>? Overlay { get; init; }

        public PixelSize? Size => vm.Selected is { Info: { } info, Error: null } ? new(info.Width, info.Height) : null;
        public string? Error => vm.Selected?.Error ?? source?.Error;

        public bool CanPlay => Size is not null;
        public bool IsPlaying => vm.IsPlaying;
        public string PreviousName => "Back by a tenth of a second (Left)";
        public string NextName => "Forward by a tenth of a second (Right)";

        public event Action? Changed;
        public event Action? StateChanged;

        public VideoPlayer(VideosViewModel vm)
        {
            this.vm = vm;
            void Update()
            {
                CloseOther();
                Changed?.Invoke();
                StateChanged?.Invoke();
            }
            vm.SelectionChanged += Update;
            vm.VideoChanged += video =>
            {
                if (video == vm.Selected) Update();
            };
            vm.TimeChanged += Redraw;
            vm.PlaybackChanged += () => StateChanged?.Invoke();
        }

        public void Redraw() => Changed?.Invoke();

        private void CloseOther()
        {
            // It is also a new one after the same video was loaded again, the file can be a different one then
            if (ReferenceEquals(vm.Selected?.Info, sourceInfo)) return;
            source?.Dispose();
            source = null;
            sourceInfo = vm.Selected?.Info;
        }

        public void Draw(SKCanvas canvas)
        {
            if (vm.Selected is not { } video) return;
            CloseOther();
            source ??= new BackgroundVideoSource(video.Path, _ => { }, Redraw);
            var picture = source.GetImage(video.Time);
            if (picture is null) canvas.Clear(SKColors.Black);
            else canvas.DrawImage(picture, 0, 0);
            Overlay?.Invoke(canvas);
        }

        public void TogglePlaying() => vm.TogglePlaying();
        public void GoToStart() => vm.GoTo(0);
        public void GoToPrevious() => Move(-1);
        public void GoToNext() => Move(1);
        public void GoToEnd() => Move(int.MaxValue / 2);

        private void Move(int offset)
        {
            if (vm.Selected is { } video) vm.GoTo(video.Position + offset);
        }
    }
}
