using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Platform.Storage;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Director;
using Skmr.Editor.App.Views.Explorer;
using Skmr.Editor.App.Views.Files;
using Skmr.Editor.App.Views.Soundbooth;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Docking;
using Skmr.Editor.UI.Components.Explorer;
using Skmr.Editor.UI.Components.Navigation;
using Skmr.Editor.UI.Components.Text;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.App.Views
{
    internal class MainView : UserControl
    {
        private static readonly FilePickerFileType projectFileType = new("Motion Graphics project") { Patterns = ["*.skmg"] };
        private static readonly FilePickerFileType layoutFileType = new("Layout") { Patterns = ["*." + LayoutsViewModel.Extension] };

        private readonly MainViewModel vm;
        private readonly DockView dock;
        private readonly Button playButton;
        private readonly StackPanel transport = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };

        // Everything that changes the composition, and what is only possible with motion graphics or with the video
        private readonly List<MenuItem> compositionItems = [];
        private readonly List<MenuItem> graphicItems = [];
        private readonly List<MenuItem> clipItems = [];
        private readonly MenuItem resetItem;
        private bool isShown;
        private bool isClosing;

        private Window Window => (Window)TopLevel.GetTopLevel(this)!;

        public MainView(MainViewModel vm)
        {
            this.vm = vm;
            resetItem = CreateItem("_Reset this area", null, () => vm.Layouts.Reset(vm.OpenArea!.Value));
            playButton = Palette.CreateButton("▶", "Play or stop (Space)", vm.Playback.TogglePlaying);

            dock = new DockView(CreatePanels(), vm.Layout);

            // New areas only have to be added here, to the enum and to LayoutsViewModel
            SideMenuItem<Area>[] areas =
            [
                CreateArea(Area.Workspaces, "Workspaces", "M2,3 H18 V17 H2 Z M2,8 H18 M8,8 V17"),
                CreateArea(Area.Files, "Files", "M2,4 H8 L10,6 H18 V16 H2 Z M2,9 H18"),
                CreateArea(Area.MotionGraphics, "Motion Graphics", "M2,2 H8 V8 H2 Z M2,12 H8 V18 H2 Z M12,2 H18 V8 H12 Z M15,12 V18 M12,15 H18"),
                CreateArea(Area.Soundbooth, "Soundbooth", "M7,5 A3,3 0 0 1 13,5 V10 A3,3 0 0 1 7,10 Z M4,9 V10 A6,6 0 0 0 16,10 V9 M10,16 V18 M7,18 H13"),
                CreateArea(Area.Director, "Director", "M2,8 H18 V17 H2 Z M2,8 L1.5,5 L16.5,2 L17,5 L2,8 M6,4 L8,6.8 M11,3 L13,5.8"),
                CreateArea(Area.NonlinearEditor, "Nonlinear Editor", "M2,4 H11 V9 H2 Z M13,4 H18 V9 H13 Z M2,12 H7 V17 H2 Z M9,12 H18 V17 H9 Z"),
                CreateArea(Area.Export, "Export", "M10,13 V2 M6,6 L10,2 L14,6 M3,11 V18 H17 V11"),
            ];
            // The workspace belongs to the whole project, the areas below it are its tools
            static SideMenuItem<Area> CreateArea(Area area, string name, string icon)
                => new(area, name, icon, $"{name} (Ctrl+{(int)area}), click again to close", area == Area.Workspaces);
            var menu = new SideMenu<Area>(areas, vm.Toggle);
            vm.OpenAreaChanged += () => menu.Show(vm.OpenArea);
            menu.Show(vm.OpenArea);

            Background = Palette.Border;
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,1,*"),
                RowDefinitions = new RowDefinitions("32,1,*"),
                Children =
                {
                    CreateToolbar().Row(0).ColSpan(3),
                    menu.Row(2).Col(0),
                    dock.Row(2).Col(2),
                },
            };

            void UpdatePanels()
            {
                if (dock.Layout != vm.Layout || !isShown)
                {
                    isShown = true;
                    // Hiding a text box does not complete its input
                    TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
                    dock.Show(vm.Layout, LayoutsViewModel.HasTabs(vm.OpenArea), vm.OpenArea is { } area ? LayoutsViewModel.GetChoices(area, x => areas.First(y => y.Value == x).Name) : []);
                }
                var (hasClips, hasLayers) = (vm.IsVisible(PanelIds.Timeline), vm.IsVisible(PanelIds.Layers));
                transport.IsVisible = vm.IsPlaybackVisible;
                foreach (var item in compositionItems) item.IsEnabled = hasClips || hasLayers;
                foreach (var item in graphicItems) item.IsEnabled = hasLayers;
                foreach (var item in clipItems) item.IsEnabled = hasClips;
                resetItem.IsEnabled = LayoutsViewModel.HasTabs(vm.OpenArea);
            }
            vm.Document.InputCompleting += () => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            // The areas are also changed by undo and by other projects
            vm.PanelsChanged += UpdatePanels;
            UpdatePanels();

            vm.Playback.IsPlayingChanged += () => playButton.Content = vm.Playback.IsPlaying ? "■" : "▶";
            vm.Document.Changed += _ => UpdateTitle();
            AttachedToVisualTree += (_, _) =>
            {
                // On the window, so that the keys work wherever the focus is
                Window.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
                Window.Closing += OnClosing;
                // Closes the webcam
                Window.Closed += (_, _) => vm.Soundbooth.IsActive = false;
                UpdateTitle();
            };
        }

        /// <summary>
        /// Everything that can be placed in the areas. Where it is normally is in <see cref="LayoutsViewModel"/>.
        /// If no visible panel has key priority, the first one of them gets the keys.
        /// </summary>
        private IEnumerable<DockItem> CreatePanels()
        {
            var files = new FilePanels(vm.Files, vm.Videos, vm.Notes,
            [
                new ScriptPage(vm),
                new VideoPage(vm.Files, vm.Videos, vm.Profiles, vm.Notes, vm.Details),
                new AudioPage(vm.Files, vm.Sounds, vm.Notes, vm.Details),
                new PicturePage(vm.Files, vm.Details),
            ], () => vm.IsVisible(PanelIds.FileList));
            var notes = new NotesPanel(vm.Notes, Playhead.Create(vm.Videos, vm.Sounds));
            var soundbooth = new SoundboothControl(vm, () => Save(false));
            var example = new ExampleControl(vm);
            var clipTimeline = new ClipTimelineControl(vm);
            return
            [
                new(PanelIds.Timeline, "Timeline", clipTimeline) { GetCommand = GetEditorCommand, MinimumSize = new(400, 150) },
                new(PanelIds.Layers, "Timeline", new TimelineControl(vm)) { GetCommand = GetEditorCommand, MinimumSize = new(400, 150) },
                new(PanelIds.Example, "Example", example) { GetCommand = CreateCommands(example.GetCommand), MinimumSize = new(400, 160) },
                new(PanelIds.Reader, "Reader", soundbooth) { GetCommand = CreateCommands((key, _) => soundbooth.GetCommand(key)), MinimumSize = new(300, 260) },
                new(PanelIds.File, "File", files.Page) { GetCommand = CreateCommands(files.GetPageCommand), MinimumSize = new(300, 160) },
                new(PanelIds.Preview, "Preview", new PreviewControl(vm.Document, vm.Playback, vm.RenderCache)) { GetCommand = CreateCommands(GetPlaybackCommand) },
                new(PanelIds.Passages, "Script", new PassageList(vm)) { GetCommand = CreateCommands((key, _) => GetSoundboothCommand(key)), MinimumSize = new(200, 120) },
                new(PanelIds.Plan, "Plan", new PlanView(vm)) { GetCommand = CreateCommands((key, _) => ExampleControl.GetPlanCommand(vm.Director, key)), MinimumSize = new(300, 120) },
                new(PanelIds.Rules, "Rules", new RulesView(vm)) { MinimumSize = new(300, 160) },
                new(PanelIds.FileList, "Files", files.List) { GetCommand = CreateCommands((key, _) => files.GetListCommand(key)), MinimumSize = new(200, 120) },
                new(PanelIds.Notes, "Notes", notes) { GetCommand = CreateCommands((key, _) => notes.GetCommand(key)), MinimumSize = new(200, 120) },
                new(PanelIds.Takes, "Takes", new TakeList(vm.Soundbooth)) { GetCommand = CreateCommands((key, _) => GetSoundboothCommand(key)), MinimumSize = new(240, 100) },
                new(PanelIds.Explorer, "Explorer", new ExplorerView(new ClipExplorer(vm, clipTimeline), ExplorerLayout.Tiles)) { MinimumSize = new(140, 120) },
                new(PanelIds.Material, "Material", new ExplorerView(new DirectorExplorer(vm), ExplorerLayout.Rows)) { MinimumSize = new(200, 120) },
                new(PanelIds.PlanSettings, "Settings", new DirectorSettings(vm)) { MinimumSize = new(240, 100) },
                new(PanelIds.Composition, "Composition", new MotionGraphicsControl(vm)) { MinimumSize = new(300, 280) },
                new(PanelIds.Easing, "Easing", new EasingControl(vm)) { MinimumSize = new(200, 120) },
                new(PanelIds.Clip, "Properties", new ElementControl(vm, isClip: true)) { MinimumSize = new(240, 100) },
                new(PanelIds.Workspaces, "Workspaces", new WorkspacesControl(vm.Workspaces)),
                new(PanelIds.Export, "Export", new ExportControl(vm.Document, vm.Export)) { MinimumSize = new(300, 160) },
            ];

            // The takes can also be played without the reader, but not be recorded
            Action? GetSoundboothCommand(Key key)
                => vm.IsVisible(PanelIds.Reader) || key is Key.Up or Key.Down || (key == Key.Space && vm.IsVisible(PanelIds.Takes)) ? soundbooth.GetCommand(key) : null;
        }

        private Panel CreateToolbar()
        {
            var export = CreateItem("_Export video…", "Ctrl+M", () => vm.Open(Area.Export));
            MenuItem CreateCompositionItem(string text, string gesture, Action action, List<MenuItem>? items = null)
            {
                var item = CreateItem(text, gesture, action);
                (items ?? compositionItems).Add(item);
                return item;
            }

            var menu = new Menu
            {
                Items =
                {
                    new MenuItem
                    {
                        Header = "_File",
                        Items =
                        {
                            CreateItem("_New", "Ctrl+N", New),
                            CreateItem("_Open…", "Ctrl+O", Open),
                            CreateItem("_Save", "Ctrl+S", async () => await Save(false)),
                            CreateItem("Save _as…", "Ctrl+Shift+S", async () => await Save(true)),
                            new Separator(),
                            export,
                        },
                    },
                    new MenuItem
                    {
                        Header = "_Edit",
                        Items =
                        {
                            CreateItem("_Undo", "Ctrl+Z", Undo),
                            CreateItem("_Redo", "Ctrl+Y", Redo),
                            new Separator(),
                            CreateCompositionItem("_Copy keyframes", "Ctrl+C", vm.Keyframes.Copy, graphicItems),
                            CreateCompositionItem("_Paste keyframes", "Ctrl+V", vm.Keyframes.Paste, graphicItems),
                            CreateCompositionItem("Select _all keyframes", "Ctrl+A", vm.Keyframes.SelectAll, graphicItems),
                            CreateCompositionItem("_Easy ease", "F9", () => vm.Keyframes.SetEasing(Easing.EaseInOut)),
                            new Separator(),
                            CreateCompositionItem("_Split clip", "S", vm.Clips.Split, clipItems),
                            CreateCompositionItem("_Group clips", "Ctrl+G", vm.Clips.Group, clipItems),
                            CreateCompositionItem("U_ngroup clips", "Ctrl+Shift+G", vm.Clips.Ungroup, clipItems),
                            CreateCompositionItem("_Duplicate", "Ctrl+D", Duplicate),
                            CreateCompositionItem("De_lete", "Delete", Delete),
                        },
                    },
                    CreateViewMenu(),
                },
            };

            transport.With(
                Palette.CreateButton("|◀", "First frame (Home)", () => vm.Playback.GoTo(0)),
                Palette.CreateButton("◀|", "Previous keyframe or layer border (J)", () => vm.Timeline.GoToNextPoint(false)),
                playButton,
                Palette.CreateButton("|▶", "Next keyframe or layer border (K)", () => vm.Timeline.GoToNextPoint(true)),
                Palette.CreateButton("▶|", "Last frame (End)", () => vm.Playback.GoTo(vm.Document.Project.Length - 1)));

            menu.HorizontalAlignment = HorizontalAlignment.Left;
            return new Panel { Background = Palette.Background, Children = { menu, transport } };
        }

        private MenuItem CreateViewMenu()
        {
            var name = new MenuItem { IsEnabled = false };
            var menu = new MenuItem
            {
                Header = "_View",
                Items =
                {
                    name,
                    new Separator(),
                    CreateItem("_Load layout…", null, LoadLayout),
                    CreateItem("_Save layout", null, () => SaveLayout(vm.Layouts.SavePath)),
                    CreateItem("Save layout _as…", null, () => SaveLayout(null)),
                    new Separator(),
                    resetItem,
                    CreateItem("Reset a_ll areas", null, vm.Layouts.ResetAll),
                },
            };
            menu.SubmenuOpened += (_, _) =>
            {
                var layouts = vm.Layouts;
                name.Header = new TextBlock
                {
                    Text = $"{(layouts.FilePath is null ? "Default layout" : Path.GetFileNameWithoutExtension(layouts.FilePath))}{(layouts.IsChanged ? "*" : "")}{(layouts.Error is null ? "" : ": " + layouts.Error)}",
                    MaxWidth = 300,
                    TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                };
            };
            return menu;
        }

        private static MenuItem CreateItem(string text, string? gesture, Action action)
        {
            var item = new MenuItem { Header = text, InputGesture = gesture is null ? null : KeyGesture.Parse(gesture) };
            item.Click += (_, _) => action();
            return item;
        }

        private void UpdateTitle()
        {
            if (TopLevel.GetTopLevel(this) is not Window window) return;
            var name = vm.Document.FilePath is null ? "Untitled" : Path.GetFileNameWithoutExtension(vm.Document.FilePath);
            window.Title = $"{name}{(vm.Document.HasUnsavedChanges ? "*" : "")} - Motion Graphics";
        }

        #region Keyboard

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            var isCommand = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            var isShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var isAlt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
            // AltGr is reported as Ctrl and Alt, but only writes characters
            if (isCommand && isAlt) return;

            Action? action = isCommand ? GetFileCommand(e.Key, isShift) : null;

            // Everything else belongs to the control in which text is entered or an item is chosen
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            // A list that opened above the window has its own focus
            if (focused is not (TextBox or TextEditor or ComboBox or ComboBoxItem or MenuItem) && e.Source is not TextBox)
            {
                action ??= isCommand ? GetUndoCommand(e.Key, isShift) : null;
                // Everything else can also use it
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

        private Action? GetEditorCommand(KeyEventArgs e)
        {
            var isShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            return (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 ? GetEditCommand(e.Key, isShift) : GetTimelineCommand(e.Key, isShift, e.KeyModifiers.HasFlag(KeyModifiers.Alt));
        }

        private Action? GetFileCommand(Key key, bool isShift) => key switch
        {
            Key.N => New,
            Key.O => Open,
            Key.S => async () => await Save(isShift),
            Key.M => () => vm.Open(Area.Export),
            >= Key.D0 and <= Key.D9 when Enum.IsDefined((Area)(key - Key.D0)) => () => vm.Toggle((Area)(key - Key.D0)),
            _ => null,
        };

        private Action? GetUndoCommand(Key key, bool isShift) => key switch
        {
            Key.Z when isShift => Redo,
            Key.Z => Undo,
            Key.Y => Redo,
            _ => null,
        };

        private bool AreNotesVisible => vm.IsVisible(PanelIds.File) || vm.IsVisible(PanelIds.Notes);

        // The passage that is being recorded has to stay
        private void Undo()
        {
            if (vm.Soundbooth.IsRecording) return;
            vm.Document.CompleteInput();
            // Notes do not belong to the project, they are only undone where they can be seen
            if (AreNotesVisible && vm.Notes.CanUndo) vm.Notes.Undo();
            else vm.Document.Undo();
        }

        private void Redo()
        {
            if (vm.Soundbooth.IsRecording) return;
            vm.Document.CompleteInput();
            if (AreNotesVisible && vm.Notes.CanRedo) vm.Notes.Redo();
            else vm.Document.Redo();
        }

        private Action? GetEditCommand(Key key, bool isShift) => key switch
        {
            Key.D => Duplicate,
            Key.G when vm.Compositions.IsVideo => isShift ? vm.Clips.Ungroup : vm.Clips.Group,
            _ when vm.Compositions.IsVideo => null,
            Key.C => vm.Keyframes.Copy,
            Key.V => vm.Keyframes.Paste,
            Key.A => vm.Keyframes.SelectAll,
            _ => null,
        };

        private Action? GetTimelineCommand(Key key, bool isShift, bool isAlt)
        {
            var step = isShift ? 10 : 1;
            return key switch
            {
                Key.S when vm.Compositions.IsVideo => vm.Clips.Split,
                Key.V when !isAlt && vm.Compositions.IsVideo => () => vm.Clips.Use(ClipTool.Select),
                Key.E when !isAlt && vm.Compositions.IsVideo => () => vm.Clips.Use(ClipTool.Edit),
                Key.Left when isAlt => () => Nudge(-step),
                Key.Right when isAlt => () => Nudge(step),
                Key.F9 => () => vm.Keyframes.SetEasing(Easing.EaseInOut),
                Key.Delete or Key.Back => Delete,
                Key.X when !isAlt => Delete,
                Key.R when vm.Compositions.IsVideo => vm.Clips.ToggleRippling,
                _ => GetPlaybackCommand(key, isShift),
            };
        }

        private Action? GetPlaybackCommand(Key key, bool isShift)
        {
            var step = isShift ? 10 : 1;
            return key switch
            {
                Key.Space => vm.Playback.TogglePlaying,
                Key.Left or Key.PageUp => () => vm.Playback.GoTo(vm.Playback.CurrentFrame - step),
                Key.Right or Key.PageDown => () => vm.Playback.GoTo(vm.Playback.CurrentFrame + step),
                Key.Home => () => vm.Playback.GoTo(0),
                Key.End => () => vm.Playback.GoTo(vm.Document.Project.Length - 1),
                Key.J => () => vm.Timeline.GoToNextPoint(false),
                Key.K => () => vm.Timeline.GoToNextPoint(true),
                _ => null,
            };
        }

        private void Nudge(int offset)
        {
            if (!vm.Compositions.IsVideo) vm.Keyframes.Nudge(offset);
            else if (vm.Clips.Selected is { } clip)
            {
                vm.Clips.Move(clip, clip.Track!, clip.Start + offset);
                vm.Clips.CompleteEdit();
            }
        }

        private void Duplicate()
        {
            if (vm.Compositions.IsVideo) vm.Clips.Duplicate();
            else vm.Layers.Duplicate();
        }

        /// <summary>Selected keyframes come first, otherwise the layer is deleted. The keyframes of clips can not be seen well enough for that.</summary>
        private void Delete()
        {
            if (vm.Compositions.IsVideo) vm.Clips.Delete();
            else if (vm.Keyframes.Selected.Count > 0) vm.Keyframes.Delete();
            else vm.Layers.Delete();
        }

        #endregion

        #region Files

        /// <summary>Completes the input in a text box, which otherwise only happens when it loses the focus.</summary>
        private void CompleteInput()
        {
            // The text of an editor is already complete, so that writing can go on after saving
            if (Window.FocusManager?.GetFocusedElement() is not TextEditor) Window.FocusManager?.ClearFocus();
            vm.Document.Commit();
        }

        /// <returns>false when the user wants to continue with the current project</returns>
        private async Task<bool> ConfirmDiscard()
        {
            vm.Soundbooth.Stop();
            CompleteInput();
            if (!vm.Document.HasUnsavedChanges) return true;

            return await Dialogs.Show(Window, "Unsaved changes", "Do you want to save the changes to the project?", "Save", "Don't save", "Cancel") switch
            {
                0 => await Save(false),
                1 => true,
                _ => false,
            };
        }

        private async Task<bool> ConfirmCancelExport()
        {
            if (await Dialogs.Show(Window, "Export", "A video is still being exported. Do you want to cancel the export?", "Cancel export", "Continue") != 0) return false;

            // The unfinished file is deleted before the program ends
            vm.Export.Cancel();
            while (vm.Export.IsRunning) await Task.Delay(20);
            return true;
        }

        private async Task<bool> ConfirmCancelAnalysis()
        {
            if (!vm.Videos.IsAnalyzing) return true;
            if (await Dialogs.Show(Window, "Analysis", "Videos are still being analyzed. Do you want to cancel the analysis?", "Cancel analysis", "Continue") != 0) return false;
            vm.Videos.CancelAll();
            return true;
        }

        private async void New()
        {
            if (await ConfirmDiscard() && await ConfirmCancelAnalysis()) vm.Document.New();
        }

        private async void Open()
        {
            if (!await ConfirmDiscard() || !await ConfirmCancelAnalysis()) return;

            var files = await Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [projectFileType] });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not string path) return;

            try
            {
                vm.Document.Open(Project.Load(await File.ReadAllTextAsync(path)), path);
            }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
            {
                await Dialogs.Show(Window, "Open", e.Message, "OK");
            }
        }

        private async Task<bool> Save(bool selectPath)
        {
            CompleteInput();
            var path = vm.Document.FilePath;
            if (path is null || selectPath)
            {
                var file = await Window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    SuggestedFileName = path is null ? "Untitled" : Path.GetFileNameWithoutExtension(path),
                    DefaultExtension = "skmg",
                    FileTypeChoices = [projectFileType],
                });
                path = file?.TryGetLocalPath();
                if (path is null) return false;
            }

            // Recording can go on meanwhile
            var project = vm.Document.Project;
            var text = project.Save();
            try
            {
                await File.WriteAllTextAsync(path, text);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Dialogs.Show(Window, "Save", e.Message, "OK");
                return false;
            }
            vm.Document.MarkAsSaved(path, text);
            return true;
        }

        private async void LoadLayout()
        {
            var files = await Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [layoutFileType] });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not string path) return;
            CompleteInput();
            try
            {
                vm.Layouts.Open(path);
            }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
            {
                await Dialogs.Show(Window, "Load layout", e.Message, "OK");
            }
        }

        /// <param name="path">null to select one</param>
        private async void SaveLayout(string? path)
        {
            CompleteInput();
            if (path is null)
            {
                var file = await Window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    SuggestedFileName = vm.Layouts.FilePath is { } old ? Path.GetFileNameWithoutExtension(old) : "Layout",
                    DefaultExtension = LayoutsViewModel.Extension,
                    FileTypeChoices = [layoutFileType],
                });
                path = file?.TryGetLocalPath();
                if (path is null) return;
            }
            try
            {
                vm.Layouts.Save(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Dialogs.Show(Window, "Save layout", e.Message, "OK");
            }
        }

        private async void OnClosing(object? sender, WindowClosingEventArgs e)
        {
            if (isClosing) return;
            vm.Soundbooth.Stop();
            CompleteInput();
            if (!vm.Document.HasUnsavedChanges && !vm.Export.IsRunning && !vm.Videos.IsAnalyzing) return;

            e.Cancel = true;
            if (!await ConfirmDiscard()) return;
            if (!await ConfirmCancelAnalysis()) return;
            if (vm.Export.IsRunning && !await ConfirmCancelExport()) return;
            isClosing = true;
            Window.Close();
        }

        #endregion
    }
}
