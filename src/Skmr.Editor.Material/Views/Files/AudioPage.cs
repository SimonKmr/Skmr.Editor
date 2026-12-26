using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Timeline.Notes;
using Skmr.Editor.Material.Views.Timeline.Sounds;
using Skmr.Editor.UI.Components.Timeline;
using Skmr.Editor.UI.Components;
using System;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>The opened sound as a waveform, which can be played</summary>
    public class AudioPage : UserControl, IFilePage
    {
        private readonly SoundsViewModel vm;
        private readonly NotesViewModel notes;

        public FileKind Kind => FileKind.Audio;
        Control IFilePage.Content => this;

        /// <param name="details">null if the program shows the metadata at another place, for example with a <see cref="MetadataPanel"/></param>
        public AudioPage(FilesViewModel files, SoundsViewModel vm, NotesViewModel notes, FileDetailsViewModel? details = null)
        {
            (this.vm, this.notes) = (vm, notes);
            var play = Palette.CreateButton("", "Play or stop (Space)", vm.TogglePlaying);
            play.Background = Palette.Item;
            var problem = new TextBlock { FontSize = 11, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center };
            var header = new FileHeader(files, details, problem, play);
            var error = new TextBlock
            {
                FontSize = 12,
                Foreground = Palette.Error,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var timeline = new TimelineView(new SoundTimeline(vm, notes), 160);

            Background = Palette.Track;
            var content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,1,*,Auto"),
                Children = { header.Row(0), new Panel { Children = { timeline, error } }.Row(2) },
            };
            if (details is not null) content.Children.Add(new DetailsView(details, isBelow: true).Row(3));
            Content = content;

            void Update()
            {
                if (vm.Selected is not SoundViewModel sound) return;
                header.SetDetails(sound.Info is { } info ? $"{info.SampleRate / 1000.0:0.#} kHz, {GetChannels(info.Channels)}, {VideoTexts.GetDuration(info.Duration)}" : null);
                play.Content = vm.IsPlaying ? "■ Stop" : "▶ Play";
                play.IsEnabled = sound.Info is not null && sound.Error is null;
                problem.Text = play.IsEnabled ? vm.PlayError : null;
                timeline.IsVisible = sound.Error is null;
                error.Text = sound.Error;
            }
            vm.SelectionChanged += Update;
            vm.Changed += Update;
        }

        private static string GetChannels(int channels) => channels switch
        {
            1 => "mono",
            2 => "stereo",
            _ => $"{channels} channels",
        };

        public Action? GetCommand(Key key, bool isShift) => GetCommand(vm, notes, key, isShift);

        /// <returns>What a key does with the opened sound, null for nothing</returns>
        public static Action? GetCommand(SoundsViewModel vm, NotesViewModel notes, Key key, bool isShift)
        {
            if (vm.Selected is not SoundViewModel sound) return null;
            // A tenth of a second or a whole one, like for videos
            var step = SoundViewModel.PositionsPerSecond / (isShift ? 1 : 10);
            return key switch
            {
                Key.Space => vm.TogglePlaying,
                Key.Left => () => vm.GoTo(sound.Position - step),
                Key.Right => () => vm.GoTo(sound.Position + step),
                Key.Home => () => vm.GoTo(0),
                Key.End => () => vm.GoTo(sound.Length - 1),
                _ => NoteRows.GetCommand(notes, key, sound.Time),
            };
        }
    }
}
