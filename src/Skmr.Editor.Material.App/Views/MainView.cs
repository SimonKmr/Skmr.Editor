using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Skmr.Editor.Material.App.ViewModels;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.Material.Views.Timeline.Notes;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Docking;
using Skmr.Editor.UI.Components.Explorer;
using Skmr.Editor.UI.Components.Navigation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.Material.App.Views
{
    internal class MainView : UserControl
    {
        private const string LibraryIcon = "M2,2 H8 V8 H2 Z M12,2 H18 V8 H12 Z M2,12 H8 V18 H2 Z M12,12 H18 V18 H12 Z";
        private const string ReviewIcon = "M2,4 H18 V16 H2 Z M8,7 L13,10 L8,13 Z";
        private const string AnalysisIcon = "M2,17 H18 M2,13 L6,8 L9,11 L13,4 L18,9";
        private const string AnalyzersIcon = "M9,2.5 A6.5,6.5 0 1 1 8.99,2.5 Z M13.7,13.7 L18,18 M5.5,9 H7.5 L9,6 L10.5,12 L11.5,9 H12.5";

        private readonly MainViewModel vm;
        private readonly DockView dock;
        private bool isClosing;

        private Window Window => (Window)TopLevel.GetTopLevel(this)!;

        public MainView(MainViewModel vm)
        {
            this.vm = vm;
            // New areas only have to be added here, to the enum and to the layouts of MainViewModel
            CardItem<Area>[] cards =
            [
                new(Area.Library, "Library", "All files of your folders, with filters", LibraryIcon),
                new(Area.Analyzers, "Analyzers", "See what is measured, and choose it", AnalyzersIcon),
                new(Area.Analysis, "Analysis", "Measure the videos of whole folders", AnalysisIcon),
                new(Area.Review, "Review", "Watch files and write something down", ReviewIcon),
            ];
            var names = cards.ToDictionary(x => x.Value, x => x.Name);
            names.Add(Area.Workspaces, "Workspaces");
            var menu = new SideMenu<Area>(
            [
                new(Area.Workspaces, "Workspaces", "M2,3 H18 V17 H2 Z M2,8 H18 M8,8 V17", "Workspaces (Ctrl+0)", IsSeparated: true),
                .. cards.Select(x => new SideMenuItem<Area>(x.Value, x.Name, x.Icon, $"{x.Description} (Ctrl+{(int)x.Value})")),
            ], vm.Open);

            var viewer = new ViewerPanel(vm);
            var details = new AnalyzerDetails(vm);
            var list = new ShownFiles(vm);
            dock = new DockView(CreatePanels(cards, viewer, details, list), vm.Layout);

            Background = Palette.Border;
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,1,*"),
                RowDefinitions = new RowDefinitions("32,1,*"),
                Children =
                {
                    CreateMenu().Row(0).ColSpan(3),
                    menu.Row(2).Col(0),
                    dock.Row(2).Col(2),
                },
            };

            DockLayout? shown = null;
            void UpdatePanels()
            {
                if (shown != vm.Layout)
                {
                    shown = vm.Layout;
                    dock.Show(vm.Layout, vm.OpenArea != Area.Workspaces, vm.Layouts.GetChoices(vm.OpenArea, x => names[x]));
                }
                menu.Show(vm.OpenArea);
                viewer.IsActive = vm.IsVisible(PanelIds.Viewer);
                details.IsActive = vm.IsVisible(PanelIds.Analyzer);
                if (vm.IsVisible(PanelIds.FileList)) list.Refresh();
            }
            vm.PanelsChanged += UpdatePanels;
            UpdatePanels();

            vm.InputCompleting += () => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            // While a sound or video is playing several ones can be added without interruption, and named later
            vm.Notes.Added += () =>
            {
                if (!vm.Sounds.IsPlaying && !vm.Videos.IsPlaying) vm.Notes.EditName();
            };

            AddDrop();
            var isAttached = false;
            AttachedToVisualTree += (_, _) =>
            {
                if (isAttached) return;
                isAttached = true;
                // On the window, so that the keys work wherever the focus is
                Window.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
                Window.Closing += OnClosing;
                vm.Refresh();
            };
        }

        /// <summary>Everything that can be placed in the areas. Where it is normally is in <see cref="MainViewModel"/>.</summary>
        private IEnumerable<DockItem> CreatePanels(IReadOnlyList<CardItem<Area>> cards, ViewerPanel viewer, AnalyzerDetails details, ShownFiles list)
        {
            var files = new FilesPanel(vm);
            var fileList = new ExplorerView(list, ExplorerLayout.Rows);
            var notes = new NotesPanel(vm.Notes, Playhead.Create(vm.Videos, vm.Sounds));
            var metadata = new StackPanel { Children = { new SelectionHeader(vm), new MetadataPanel(vm.Details) } };
            return
            [
                new(PanelIds.Files, "Files", files) { GetCommand = CreateCommands((key, _) => files.GetCommand(key)), MinimumSize = new(280, 200) },
                new(PanelIds.Timeline, "Timeline", new TimelinePanel(vm)) { GetCommand = CreateCommands((key, isShift) => TimelinePanel.GetCommand(vm, key, isShift)), SingleKeys = NoteRows.SingleKeys, MinimumSize = new(400, 120) },
                new(PanelIds.Viewer, "Viewer", viewer) { GetCommand = CreateCommands((key, isShift) => TimelinePanel.GetCommand(vm, key, isShift)), SingleKeys = NoteRows.SingleKeys, MinimumSize = new(280, 160) },
                new(PanelIds.Notes, "Notes", notes) { GetCommand = CreateCommands((key, _) => notes.GetCommand(key)), SingleKeys = NoteRows.SingleKeys, MinimumSize = new(200, 120) },
                new(PanelIds.Analyzer, "Analyzer", details) { GetCommand = CreateCommands(GetVideoCommand), MinimumSize = new(400, 300) },
                new(PanelIds.FileList, "Files", fileList) { GetCommand = CreateCommands((key, _) => fileList.IsKeyboardFocusWithin && key is Key.Up or Key.Down ? DockItem.LeaveToFocus : null), MinimumSize = new(180, 120) },
                new(PanelIds.Folders, "Folders", new FoldersPanel(vm.Library)) { MinimumSize = new(200, 160) },
                new(PanelIds.Selection, "Selection", new SelectionPanel(vm)) { GetCommand = CreateCommands((key, _) => NoteRows.GetDeleteCommand(vm.Notes, key)), MinimumSize = new(220, 160) },
                new(PanelIds.Metadata, "Metadata", SelectionPanel.CreateContent(vm, metadata)) { MinimumSize = new(MetadataPanel.MinimumWidth, 160) },
                new(PanelIds.Folder, "Folder", new AnalysisFolderPanel(vm)) { MinimumSize = new(220, 160) },
                new(PanelIds.Queue, "Queue", new QueuePanel(vm)) { MinimumSize = new(500, 160) },
                new(PanelIds.Analyzers, "Analyzers", new AnalyzerList(vm)) { MinimumSize = new(280, 160) },
                new(PanelIds.Workspaces, "Workspaces", new CardPage<Area>("Workspaces", "Every workspace is made for one step. You can switch between them at any time.", cards, vm.Open)),
            ];

            // Without the notes, which are not visible there
            Action? GetVideoCommand(Key key, bool isShift) => key is Key.Left or Key.Right or Key.Home or Key.End ? VideoPage.GetCommand(vm.Videos, vm.Notes, key, isShift) : null;
        }

        private Control CreateMenu()
        {
            var undo = CreateItem("_Undo", "Ctrl+Z", Undo);
            var redo = CreateItem("_Redo", "Ctrl+Y", Redo);
            var edit = new MenuItem { Header = "_Edit", Items = { undo, redo } };
            edit.SubmenuOpened += (_, _) => (undo.IsEnabled, redo.IsEnabled) = (AreNotesVisible && vm.Notes.CanUndo, AreNotesVisible && vm.Notes.CanRedo);
            var reset = CreateItem("_Reset this workspace", null, () => vm.ResetLayout(vm.OpenArea));
            var view = new MenuItem { Header = "_View", Items = { reset } };
            view.SubmenuOpened += (_, _) => reset.IsEnabled = vm.Layouts.Contains(vm.OpenArea);
            var menu = new Menu
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Items =
                {
                    new MenuItem
                    {
                        Header = "_File",
                        Items =
                        {
                            CreateItem("_Add folder…", "Ctrl+O", AddFolder),
                            CreateItem("_Read folders again", "F5", vm.Refresh),
                        },
                    },
                    edit,
                    view,
                },
            };
            return new Panel { Background = Palette.Background, Children = { menu } };
        }

        private static MenuItem CreateItem(string text, string? gesture, Action action)
        {
            var item = new MenuItem { Header = text, InputGesture = gesture is null ? null : KeyGesture.Parse(gesture) };
            item.Click += (_, _) => action();
            return item;
        }

        private void AddFolder() => FoldersPanel.AddFolder(vm.Library, this);

        private void AddDrop()
        {
            DragDrop.SetAllowDrop(this, true);
            AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Link : DragDropEffects.None);
            AddHandler(DragDrop.DropEvent, async (_, e) =>
            {
                // A file belongs to the library with its folder
                var paths = (e.Data.GetFiles() ?? []).Select(x => x.TryGetLocalPath()).OfType<string>().Select(x => Directory.Exists(x) ? x : Path.GetDirectoryName(x)!).Distinct().ToArray();
                if (paths.Length > 0) vm.Open(Area.Library);
                foreach (var path in paths) await vm.Library.AddFolder(path);
            });
        }

        #region Keyboard

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            var isCommand = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            var isShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            // AltGr is reported as Ctrl and Alt, but only writes characters
            if (isCommand && e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;

            Action? action = e.Key switch
            {
                Key.F5 => vm.Refresh,
                Key.O when isCommand => AddFolder,
                >= Key.D0 and <= Key.D9 when isCommand && Enum.IsDefined((Area)(e.Key - Key.D0)) => () => vm.Open((Area)(e.Key - Key.D0)),
                _ => null,
            };
            // Everything else belongs to the control in which text is entered or an item is chosen
            var focused = Window.FocusManager?.GetFocusedElement();
            if (focused is not (TextBox or ComboBox or ComboBoxItem or MenuItem) && e.Source is not TextBox)
            {
                action ??= e.Key switch
                {
                    Key.Z when isCommand => isShift ? Redo : Undo,
                    Key.Y when isCommand => Redo,
                    _ => null,
                };
                if (e.Key == Key.Escape && dock.Escape())
                {
                    e.Handled = true;
                    return;
                }
                action ??= dock.GetCommand(e);
            }
            if (action is null || action == DockItem.LeaveToFocus) return;
            action();
            e.Handled = true;
        }

        private static Func<KeyEventArgs, Action?> CreateCommands(Func<Key, bool, Action?> get)
            => e => (e.KeyModifiers & ~KeyModifiers.Shift) == 0 ? get(e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Shift)) : null;

        // Otherwise nobody would see what changed
        private bool AreNotesVisible => vm.IsVisible(PanelIds.Notes) || vm.IsVisible(PanelIds.Selection) || vm.IsVisible(PanelIds.Timeline);

        private void Undo()
        {
            Window.FocusManager?.ClearFocus();
            if (AreNotesVisible && vm.Notes.CanUndo) vm.Notes.Undo();
        }

        private void Redo()
        {
            Window.FocusManager?.ClearFocus();
            if (AreNotesVisible && vm.Notes.CanRedo) vm.Notes.Redo();
        }

        #endregion

        private async void OnClosing(object? sender, WindowClosingEventArgs e)
        {
            if (isClosing) return;
            // Completes the input in a text box
            Window.FocusManager?.ClearFocus();
            if (vm.Queue.IsActive)
            {
                e.Cancel = true;
                if (await Dialogs.Show(Window, "Analysis", "Videos are still being analyzed. Do you want to cancel the analysis?", "Cancel analysis", "Continue") != 0) return;
                vm.Queue.CancelAll();
            }
            vm.SaveSettings();
            isClosing = true;
            if (e.Cancel) Dispatcher.UIThread.Post(Window.Close);
        }
    }
}
