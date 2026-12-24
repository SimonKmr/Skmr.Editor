using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Videos
{
    /// <summary>All videos of the project, and everything about the selected one. New videos can be dropped anywhere.</summary>
    internal class VideosControl : UserControl
    {
        private readonly VideosViewModel vm;
        private readonly Border dropHint = new()
        {
            BorderBrush = Palette.Accent,
            BorderThickness = new(2),
            IsHitTestVisible = false,
            IsVisible = false,
        };

        public VideosControl(VideosViewModel vm)
        {
            this.vm = vm;
            Background = Palette.Border;
            Content = new Panel
            {
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("420,1,*"),
                        Children = { new VideoListControl(vm, SelectFiles).Col(0), new VideoPage(vm).Col(2) },
                    },
                    dropHint,
                },
            };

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
                vm.Add(GetVideos((e.Data.GetFiles() ?? []).Select(x => x.TryGetLocalPath()).OfType<string>()));
                e.Handled = true;
            });
        }

        // Folders are replaced by their videos. A single file is always added, its page shows why it can not be used.
        private static IEnumerable<string> GetVideos(IEnumerable<string> paths)
        {
            foreach (var path in paths)
            {
                if (!Directory.Exists(path)) yield return path;
                else foreach (var file in GetFiles(path)) yield return file;
            }
        }

        private static string[] GetFiles(string folder)
        {
            try
            {
                return Directory.GetFiles(folder)
                    .Where(x => FileTypes.VideoExtensions.Contains(Path.GetExtension(x), StringComparer.OrdinalIgnoreCase))
                    .Order().ToArray();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        private async void SelectFiles()
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = true,
                FileTypeFilter = [FileTypes.Videos],
            });
            vm.Add(files.Select(x => x.TryGetLocalPath()).OfType<string>());
        }
    }
}
