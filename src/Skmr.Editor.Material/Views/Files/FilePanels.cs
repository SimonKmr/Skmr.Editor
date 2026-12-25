using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components.Docking;
using Skmr.Editor.UI.Components.Explorer;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.Material.Views.Files
{
    /// <summary>The list of all files, and the page for the kind of the opened one. New files can be dropped on both of them.</summary>
    public class FilePanels
    {
        private readonly FilesViewModel vm;
        private readonly NotesViewModel notes;
        private readonly Func<bool> isListVisible;
        private readonly ExplorerView list;
        private readonly IReadOnlyList<IFilePage> pages;

        public Control List { get; }
        public Control Page { get; }

        /// <param name="pages">One for every kind of file that can be opened</param>
        /// <param name="isListVisible">Whether <see cref="List"/> can be seen at the moment</param>
        public FilePanels(FilesViewModel vm, VideosViewModel videos, NotesViewModel notes, IReadOnlyList<IFilePage> pages, Func<bool> isListVisible)
        {
            (this.vm, this.notes, this.pages, this.isListVisible) = (vm, notes, pages, isListVisible);
            var listPanel = new ContentControl();
            listPanel.Content = list = new ExplorerView(new FileExplorer(vm, videos, notes, listPanel), ExplorerLayout.Rows);

            var hint = new TextBlock
            {
                Text = "Drop files or folders here",
                FontSize = 12,
                Foreground = Palette.DimText,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var content = new Panel { Background = Palette.Track, Children = { hint } };
            content.Children.AddRange(pages.Select(x => x.Content));
            List = CreateDropArea(listPanel);
            Page = CreateDropArea(content);

            void Update()
            {
                foreach (var page in pages) page.Content.IsVisible = page.Kind == vm.Opened?.Kind;
                hint.IsVisible = vm.Opened is null;
            }
            vm.OpenedChanged += Update;
            Update();
        }

        private Panel CreateDropArea(Control content)
        {
            var hint = new Border { BorderBrush = Palette.Accent, BorderThickness = new(2), IsHitTestVisible = false, IsVisible = false };
            var result = new Panel { Children = { content, hint } };
            DragDrop.SetAllowDrop(result, true);
            result.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            {
                var hasFiles = e.Data.Contains(DataFormats.Files);
                e.DragEffects = hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
                hint.IsVisible = hasFiles;
                e.Handled = true;
            });
            result.AddHandler(DragDrop.DragLeaveEvent, (_, _) => hint.IsVisible = false);
            result.AddHandler(DragDrop.DropEvent, (_, e) =>
            {
                hint.IsVisible = false;
                vm.Add((e.Data.GetFiles() ?? []).Select(x => x.TryGetLocalPath()).OfType<string>());
                e.Handled = true;
            });
            return result;
        }

        /// <returns>What a key does in the list, null for nothing</returns>
        public Action? GetListCommand(Key key)
        {
            if (list.IsFolderFocused && key is (Key.Left or Key.Right or Key.Home or Key.End)) return DockItem.LeaveToFocus;
            if (list.IsKeyboardFocusWithin && key is (Key.Up or Key.Down)) return DockItem.LeaveToFocus;
            // The selected marker or segment is more important than its file
            return key == Key.Delete && notes.Selected is not null ? GetPageCommand(key, false) : GetRemoveCommand(key);
        }

        // Also for the opened file, the list next to it shows which one that is
        private Action? GetRemoveCommand(Key key)
            => key == Key.Delete && vm.Opened is { } file && vm.IsInCollection(file) && list.IsSelectionVisible && isListVisible() ? () => vm.Remove(file) : null;

        /// <returns>What a key does with the opened file, null for nothing</returns>
        public Action? GetPageCommand(Key key, bool isShift)
        {
            if (vm.Opened is { } file && pages.FirstOrDefault(x => x.Kind == file.Kind)?.GetCommand(key, isShift) is { } command) return command;
            // There it deletes markers and segments, pressing it once more must not remove the file
            return vm.Opened is { Kind: FileKind.Video or FileKind.Audio } ? (key is Key.Delete or Key.X ? () => { } : null) : GetRemoveCommand(key);
        }
    }
}
