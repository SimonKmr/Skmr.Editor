using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.App.Views.Soundbooth
{
    /// <summary>Chooses which script is recorded and directed, it becomes the one of the project.</summary>
    internal class ScriptBox : UserControl
    {
        /// <param name="File">null for the script that was written in the project, and to open a folder</param>
        private record Item(string Name, string Folder, SourceFile? File, bool IsFolder = false);

        private readonly MainViewModel vm;
        private readonly ComboBox list = Palette.CreateComboBox();
        private readonly Button reload;
        private bool isUpdating;

        public ScriptBox(MainViewModel vm)
        {
            this.vm = vm;
            list.Width = double.NaN;
            list.Height = 26;
            list.FontSize = 12;
            list.HorizontalAlignment = HorizontalAlignment.Stretch;
            list.MaxDropDownHeight = 420;
            list.PlaceholderText = "Choose a script";
            list.ItemTemplate = new FuncDataTemplate<Item>((item, _) => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }.With(
                new TextBlock { Text = item?.Name, Foreground = item?.IsFolder == true ? Palette.Accent : Palette.Text },
                new TextBlock { Text = item?.Folder, Foreground = Palette.DimText }));
            reload = Palette.CreateButton("↻", "Reads the file again, after it was changed in another program", () => Use(new SourceFile(vm.Document.Project.ScriptPath!, "", FileKind.Script)));
            reload.Background = Palette.Item;
            reload.Height = 26;
            reload.Margin = new(6, 0, 0, 0);
            Content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { list.Col(0), reload.Col(1) } };

            list.SelectionChanged += (_, _) =>
            {
                if (isUpdating || list.SelectedItem is not Item item) return;
                if (item.IsFolder) OpenFolder();
                else if (item.File is not null) Use(item.File);
            };
            list.DropDownClosed += (_, _) => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            vm.Soundbooth.Changed += Update;
            vm.Director.Changed += Update;
            vm.Files.FolderChanged += UpdateVisible;
            Update();
        }

        private void UpdateVisible()
        {
            if (IsEffectivelyVisible) Update();
        }

        private void Update()
        {
            var project = vm.Document.Project;
            var items = new List<Item>();
            var hasFile = project.ScriptPath is not null;
            if (!hasFile && !string.IsNullOrWhiteSpace(project.Script)) items.Add(new("Written in this project", "", null));
            var scripts = vm.Blocks.GetScripts();
            // Its folder is not opened
            if (hasFile && !scripts.Any(IsCurrent)) scripts = [new SourceFile(project.ScriptPath!, "", FileKind.Script), .. scripts];
            items.AddRange(scripts.Select(x => new Item(Path.GetFileNameWithoutExtension(x.Name), x.Folder, x)));
            items.Add(new("Open folder…", "", null, IsFolder: true));

            isUpdating = true;
            // Otherwise the opened list would be closed
            if (list.ItemsSource is not List<Item> old || !old.SequenceEqual(items)) list.ItemsSource = items;
            list.SelectedItem = items.FirstOrDefault(x => hasFile ? x.File is not null && IsCurrent(x.File) : x.File is null && !x.IsFolder);
            list.IsEnabled = reload.IsEnabled = !vm.Soundbooth.IsRecording;
            reload.IsVisible = hasFile;
            isUpdating = false;
        }

        private bool IsCurrent(SourceFile file) => FilesViewModel.PathComparer.Equals(file.Path, vm.Document.Project.ScriptPath);

        private async void Use(SourceFile file)
        {
            var project = vm.Document.Project;
            if (vm.Blocks.HasOwnScript && TopLevel.GetTopLevel(this) is Window window
                && await Dialogs.Show(window, "Script", "The current script was written or changed in this project. Do you want to replace it? The takes stay in the project.", "Replace", "Cancel") != 0)
            {
                Update();
                return;
            }
            if (vm.Document.Project == project) await vm.Soundbooth.UseScript(file);
            Update();
        }

        private async void OpenFolder()
        {
            Update();
            var folders = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open folder" });
            if (folders.Count == 0 || folders[0].TryGetLocalPath() is not string path) return;
            await vm.Files.OpenFolder(path);
            if (IsEffectivelyVisible && !vm.Soundbooth.IsRecording) Dispatcher.UIThread.Post(() => list.IsDropDownOpen = true, DispatcherPriority.Background);
        }
    }
}
