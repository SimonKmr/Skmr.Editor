using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Explorer;
using System;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Files
{
    /// <summary>The list of all files, and the page for the kind of the opened one. New files can be dropped anywhere.</summary>
    internal class FilesControl : UserControl
    {
        private readonly FilesViewModel vm;
        private readonly ExplorerView list;
        private readonly IFilePage[] pages;

        public FilesControl(MainViewModel main)
        {
            vm = main.Files;
            list = new ExplorerView(new FileExplorer(vm, main.Videos, this), ExplorerLayout.Rows);
            pages = [new ScriptPage(main), new VideoPage(vm, main.Videos, main.Details), new AudioPage(vm, main.Sounds, main.Details), new PicturePage(vm, main.Details)];

            var hint = new TextBlock
            {
                Text = "Drop files or folders here",
                FontSize = 12,
                Foreground = Palette.DimText,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var dropHint = new Border { BorderBrush = Palette.Accent, BorderThickness = new(2), IsHitTestVisible = false, IsVisible = false };
            var content = new Panel { Background = Palette.Track, Children = { hint } };
            content.Children.AddRange(pages.Select(x => x.Content));

            Background = Palette.Border;
            Content = new Panel
            {
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("320,1,*"),
                        Children = { list.Col(0), content.Col(2) },
                    },
                    dropHint,
                },
            };

            void Update()
            {
                foreach (var page in pages) page.Content.IsVisible = page.Kind == vm.Opened?.Kind;
                hint.IsVisible = vm.Opened is null;
            }
            vm.OpenedChanged += Update;
            Update();

            DragDrop.SetAllowDrop(this, true);
            AddHandler(DragDrop.DragOverEvent, (_, e) =>
            {
                var hasFiles = e.Data.Contains(DataFormats.Files);
                e.DragEffects = hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
                dropHint.IsVisible = hasFiles;
                e.Handled = true;
            });
            AddHandler(DragDrop.DragLeaveEvent, (_, _) => dropHint.IsVisible = false);
            AddHandler(DragDrop.DropEvent, (_, e) =>
            {
                dropHint.IsVisible = false;
                vm.Add((e.Data.GetFiles() ?? []).Select(x => x.TryGetLocalPath()).OfType<string>());
                e.Handled = true;
            });
        }

        /// <returns>What a key does with the opened file, null for nothing</returns>
        public Action? GetCommand(Key key, bool isShift)
        {
            if (vm.Opened is not { } file) return null;
            if (list.IsFolderFocused && key is (Key.Left or Key.Right or Key.Home or Key.End)) return null;
            if (key == Key.Delete) return vm.IsInProject(file) && list.IsSelectionVisible ? () => vm.Remove(file) : null;
            return pages.FirstOrDefault(x => x.Kind == file.Kind)?.GetCommand(key, isShift);
        }
    }
}
