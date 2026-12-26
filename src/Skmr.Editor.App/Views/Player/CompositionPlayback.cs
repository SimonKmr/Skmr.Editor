using Skmr.Editor.App.ViewModels;
using Skmr.Editor.UI.Components.Player;
using System;

namespace Skmr.Editor.App.Views.Player
{
    /// <summary>Plays the opened composition, for the buttons</summary>
    internal class CompositionPlayback(MainViewModel vm) : IPlayback
    {
        public bool CanPlay => true;
        public bool IsPlaying => vm.Playback.IsPlaying;
        public string PreviousName => "Previous keyframe or layer border (J)";
        public string NextName => "Next keyframe or layer border (K)";

        public event Action? StateChanged { add => vm.Playback.IsPlayingChanged += value; remove => vm.Playback.IsPlayingChanged -= value; }

        public void TogglePlaying() => vm.Playback.TogglePlaying();
        public void GoToStart() => vm.Playback.GoTo(0);
        public void GoToPrevious() => vm.Timeline.GoToNextPoint(false);
        public void GoToNext() => vm.Timeline.GoToNextPoint(true);
        public void GoToEnd() => vm.Playback.GoTo(vm.Document.Project.Length - 1);
    }
}
