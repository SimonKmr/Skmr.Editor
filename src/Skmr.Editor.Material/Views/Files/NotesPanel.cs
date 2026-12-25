using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Timeline.Notes;
using Skmr.Editor.UI.Components;
using System;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>The playhead of the opened file, new markers and segments are added there</summary>
    public record Playhead(Func<TimeSpan> GetTime, Func<TimeSpan> GetFileLength)
    {
        public static Playhead Create(VideosViewModel videos, SoundsViewModel sounds) => new(
            () => videos.Selected?.Time ?? sounds.Selected?.Time ?? default,
            () => videos.Selected?.Info?.Duration ?? sounds.Selected?.Info?.Duration ?? default);
    }

    /// <summary>What the user wrote down about the opened file: its tags, and its markers and segments if it has a timeline</summary>
    public class NotesPanel : UserControl
    {
        private readonly NotesViewModel vm;
        private readonly Playhead playhead;

        private bool HasTimeline => vm.Path is not null && FileKinds.Get(vm.Path) is FileKind.Video or FileKind.Audio;

        public NotesPanel(NotesViewModel vm, Playhead playhead)
        {
            (this.vm, this.playhead) = (vm, playhead);
            var error = new TextBlock { FontSize = 11, Foreground = Palette.Error, TextWrapping = TextWrapping.Wrap, Margin = new(12, 4, 8, 4) };
            // They stay the same, because something can be typed in them
            var tags = MetadataPanel.CreateSection("Tags", error, new TagEditor(vm));
            var times = MetadataPanel.CreateSection("Segments and markers", NoteList.CreateButtons(vm, playhead), new NoteList(vm));
            var sections = new StackPanel { Margin = new(0, 0, 0, 12), Children = { tags, times } };
            var hint = new TextBlock
            {
                Text = "Open a file to write something down about it",
                FontSize = 12,
                Foreground = Palette.DimText,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new(12),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Background = Palette.Background;
            Content = new Panel { Children = { new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = sections }, hint } };

            void Update()
            {
                sections.IsVisible = vm.Path is not null;
                hint.IsVisible = vm.Path is null;
                times.IsVisible = HasTimeline;
                error.Text = vm.Error;
                error.IsVisible = vm.Error is not null;
            }
            vm.OpenedChanged += Update;
            Update();
        }

        /// <returns>What a key does while the panel is used, null for nothing</returns>
        public Action? GetCommand(Key key)
        {
            if (HasTimeline && NoteRows.GetCommand(vm, key, playhead.GetTime()) is { } command) return command;
            // Another panel would remove the file
            return key is Key.Delete or Key.X ? () => { } : null;
        }
    }
}
