using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Timeline.Sounds;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Timeline;
using System;

namespace Skmr.Editor.Material.Views.Timeline.Videos
{
    /// <summary>One of several sounds of a video. Any number of them can be audible at the same time.</summary>
    public class SoundTrackRow : ITimelineRow
    {
        // In an area of 20 x 20
        private const string SpeakerIcon = "M2,7 H5 L10,3 V17 L5,13 H2 Z";
        private const string AudibleIcon = "M13,7 C14.6,8.6 14.6,11.4 13,13 M15.5,4.5 C18.6,7.5 18.6,12.5 15.5,15.5";
        private const string MutedIcon = "M13,7.5 L18,12.5 M18,7.5 L13,12.5";

        private readonly VideosViewModel vm;
        private readonly VideoViewModel video;
        private readonly SoundTrackViewModel sound;
        private readonly TextBlock name = new() { FontSize = 12, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock details = new() { FontSize = 11, Foreground = Palette.DimText, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Button audible, muted;
        private NameBox? nameBox;

        private bool IsAudible => vm.IsAudible(video, sound.Index);

        public double Height => 64;
        public Control Header { get; }

        public SoundTrackRow(VideosViewModel vm, VideoViewModel video, SoundTrackViewModel sound)
        {
            (this.vm, this.video, this.sound) = (vm, video, sound);

            const string only = "Alt + click plays only this one, or all of them again";
            audible = CreateSpeaker($"Audible, click to mute it\n{only}", AudibleIcon, Palette.Accent, Palette.Accent);
            muted = CreateSpeaker($"Not audible, click to hear it as well\n{only}", MutedIcon, Palette.DimText, null);
            var speaker = new Panel { Margin = new(3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { audible, muted } };
            DockPanel.SetDock(speaker, Dock.Left);
            var text = new StackPanel { Spacing = 3, Margin = new(5, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Children = { name, details } };

            // The whole area reacts to the mouse
            var header = new DockPanel { Background = Brushes.Transparent, Children = { speaker, text } };
            header.PointerPressed += (_, e) =>
            {
                if (e.ClickCount == 2 && e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) Rename();
            };
            header.ContextRequested += (_, e) =>
            {
                new ContextMenu
                {
                    Items =
                    {
                        Palette.CreateMenuItem("Rename", true, Rename),
                        new Separator(),
                        Palette.CreateMenuItem(IsAudible ? "Mute" : "Unmute", true, () => vm.ToggleSound(sound.Index)),
                        Palette.CreateMenuItem("Play only this one", true, () => vm.PlayOnlySound(sound.Index)),
                    },
                }.Open(header);
                e.Handled = true;
            };
            Header = header;
            Refresh();
        }

        private Button CreateSpeaker(string toolTip, string icon, IBrush color, IBrush? fill)
        {
            var isOnly = false;
            var button = Palette.CreateButton("", toolTip, () =>
            {
                if (isOnly) vm.PlayOnlySound(sound.Index);
                else vm.ToggleSound(sound.Index);
            });
            Path CreatePath(string data, IBrush? inside) => new() { Data = Geometry.Parse(data), Stroke = color, StrokeThickness = 1.6, StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round, Fill = inside };
            button.Content = new Canvas { Width = 20, Height = 20, Children = { CreatePath(SpeakerIcon, fill), CreatePath(icon, null) } };
            // The click itself does not know the keys
            button.AddHandler(InputElement.PointerReleasedEvent, (_, e) => isOnly = e.KeyModifiers.HasFlag(KeyModifiers.Alt), Avalonia.Interactivity.RoutingStrategies.Tunnel);
            return button;
        }

        private void Rename() => Rename(video.GetSoundName(sound.Index), null);

        private void Rename(string text, (int, int)? selection) => nameBox = NameBox.Open(name, text, x => vm.RenameSound(video, sound.Index, x), selection) ?? nameBox;

        /// <summary>The user is still writing the name while this row is replaced by a new one. It has to be called before.</summary>
        /// <returns>Continues in the new row as soon as it is visible, null if nothing is written</returns>
        public Action<SoundTrackRow>? InterruptRenaming()
        {
            if (nameBox is not { IsOpen: true, Text: var text, Selection: var selection }) return null;
            nameBox.Close(false);
            return row => row.Rename(text, selection);
        }

        /// <summary>It is the same sound of the same video</summary>
        public bool IsSame(SoundTrackRow other) => video == other.video && sound.Index == other.sound.Index;

        public void Refresh()
        {
            (audible.IsVisible, muted.IsVisible) = (IsAudible, !IsAudible);
            name.Text = video.GetSoundName(sound.Index);
            name.Foreground = IsAudible ? Palette.Text : Palette.DimText;
            ToolTip.SetTip(name, "Double click to rename it for all videos in this folder");
            var state = WaveformRow.GetState(sound.Waveform, sound.Error);
            // Starts a sentence elsewhere
            details.Text = video.SoundNameError ?? sound.Error ?? $"Track {sound.Index + 1}{(state == "" ? "" : $", {char.ToLowerInvariant(state[0])}{state[1..]}")}";
            details.Foreground = video.SoundNameError is null && sound.Error is null ? Palette.DimText : Palette.Error;
            ToolTip.SetTip(details, video.SoundNameError ?? sound.Error);
        }

        public void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            using var opacity = context.PushOpacity(IsAudible ? 1 : 0.3);
            WaveformRow.Draw(context, area, scale, sound.Waveform, VideoViewModel.PositionsPerSecond);
        }
    }
}
