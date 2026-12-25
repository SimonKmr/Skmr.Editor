using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Platform.Storage;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Director;
using Skmr.Editor.MotionGraphics.UI.Views.Explorer;
using Skmr.Editor.MotionGraphics.UI.Views.Files;
using Skmr.Editor.MotionGraphics.UI.Views.Soundbooth;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Explorer;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    internal class MainView : UserControl
    {
        private static readonly FilePickerFileType projectFileType = new("Motion Graphics project") { Patterns = ["*.skmg"] };

        private const double MinimumTimelineHeight = 180;

        private readonly MainViewModel vm;
        private readonly FilesControl files;
        private readonly SoundboothControl soundbooth;
        private readonly DirectorControl director;
        private readonly Button playButton;
        private readonly StackPanel transport = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };

        // Everything that changes the composition, and what is only possible with motion graphics or with the video
        private readonly List<MenuItem> compositionItems = [];
        private readonly List<MenuItem> graphicItems = [];
        private readonly List<MenuItem> clipItems = [];
        private bool isClosing;

        private Window Window => (Window)TopLevel.GetTopLevel(this)!;

        public MainView(MainViewModel vm)
        {
            this.vm = vm;
            playButton = Palette.CreateButton("▶", "Play or stop (Space)", vm.Playback.TogglePlaying);

            files = new FilesControl(vm);
            soundbooth = new SoundboothControl(vm, () => Save(false));
            director = new DirectorControl(vm);
            var clipTimeline = new ClipTimelineControl(vm);

            // New areas only have to be added here and to the enum
            AreaItem[] areas =
            [
                new(Area.Workspaces, "Workspaces", "M0,0 M20,20 M2,3 H18 V17 H2 Z M2,8 H18 M8,8 V17", new WorkspacesControl(vm.Workspaces), IsFullSize: true),
                new(Area.Files, "Files", "M0,0 M20,20 M2,4 H8 L10,6 H18 V16 H2 Z M2,9 H18", files, IsFullSize: true),
                new(Area.MotionGraphics, "Motion Graphics", "M0,0 M20,20 M2,2 H8 V8 H2 Z M2,12 H8 V18 H2 Z M12,2 H18 V8 H12 Z M15,12 V18 M12,15 H18", new MotionGraphicsControl(vm)),
                new(Area.Soundbooth, "Soundbooth", "M0,0 M20,20 M7,5 A3,3 0 0 1 13,5 V10 A3,3 0 0 1 7,10 Z M4,9 V10 A6,6 0 0 0 16,10 V9 M10,16 V18 M7,18 H13", soundbooth, IsFullSize: true),
                new(Area.Director, "Director", "M0,0 M20,20 M2,8 H18 V17 H2 Z M2,8 L1.5,5 L16.5,2 L17,5 L2,8 M6,4 L8,6.8 M11,3 L13,5.8", director, IsFullSize: true),
                new(Area.NonlinearEditor, "Nonlinear Editor", "M0,0 M20,20 M2,4 H11 V9 H2 Z M13,4 H18 V9 H13 Z M2,12 H7 V17 H2 Z M9,12 H18 V17 H9 Z", new ExplorerView(new ClipExplorer(vm, clipTimeline), ExplorerLayout.Tiles) { Width = 366 }),
                new(Area.Export, "Export", "M0,0 M20,20 M10,13 V2 M6,6 L10,2 L14,6 M3,11 V18 H17 V11", new ExportControl(vm.Document, vm.Export)),
            ];

            var areaPanel = new Panel { Background = Palette.Background, Margin = new(1, 0, 0, 0) };
            areaPanel.Children.AddRange(areas.Where(x => !x.IsFullSize).Select(x => x.Content));
            var fullPanel = new Panel { Margin = new(1, 0, 0, 0) };
            fullPanel.Children.AddRange(areas.Where(x => x.IsFullSize).Select(x => x.Content));

            var timeline = new TimelineControl(vm).Row(4).ColSpan(5);
            clipTimeline.Row(4).ColSpan(5);
            var clip = new ElementControl(vm, isClip: true) { Width = 340, Margin = new(1, 0, 0, 0) }.Row(2).Col(4);
            var easing = new EasingControl(vm) { Width = 270, Margin = new(1, 0, 0, 0) }.Row(2).Col(4);
            var preview = new PreviewControl(vm.Document, vm.Playback, vm.RenderCache).Row(2).Col(3);
            var areaMenu = new AreaBar(vm, areas);
            var areaBar = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Background = Palette.Background, Content = areaMenu }.Row(2).Col(0);
            Background = Palette.Border;
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("68,Auto,1,*,Auto"),
                RowDefinitions = new RowDefinitions("32,1,*,4,334"),
                Children =
                {
                    CreateToolbar().Row(0).ColSpan(5),
                    areaPanel.Row(2).Col(1),
                    preview,
                    new GridSplitter { Background = Palette.Border, ResizeDirection = GridResizeDirection.Rows, Focusable = false }.Row(3).ColSpan(5),
                    timeline,
                    clipTimeline,
                    clip,
                    easing,
                    fullPanel.Row(2).RowSpan(3).Col(1).ColSpan(4),
                    areaBar,
                },
            };

            Content = grid;

            // In low windows the timeline becomes smaller before it covers the areas
            void UpdateHeight() => grid.RowDefinitions[4].MaxHeight = Math.Max(MinimumTimelineHeight, grid.Bounds.Height - grid.RowDefinitions.Take(4).Where(x => x.Height.IsAbsolute).Sum(x => x.Height.Value) - areaMenu.DesiredSize.Height);
            grid.SizeChanged += (_, _) => UpdateHeight();
            areaMenu.SizeChanged += (_, _) => UpdateHeight();

            void UpdateArea()
            {
                // Hiding a text box does not complete its input
                TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
                foreach (var area in areas) area.Content.IsVisible = area.Area == vm.OpenArea;

                var isFullSize = !vm.IsCompositionVisible;
                fullPanel.IsVisible = isFullSize;
                preview.IsVisible = !isFullSize;
                timeline.IsVisible = !isFullSize && !vm.Compositions.IsVideo;
                clipTimeline.IsVisible = !isFullSize && vm.Compositions.IsVideo;
                clip.IsVisible = clipTimeline.IsVisible && vm.OpenArea != Area.Export;
                easing.IsVisible = timeline.IsVisible && vm.OpenArea != Area.Export;
                vm.Explorer.IsActive = vm.OpenArea == Area.NonlinearEditor;
                areaPanel.IsVisible = vm.OpenArea is not null && !isFullSize;
                transport.IsVisible = !isFullSize;
                foreach (var item in compositionItems) item.IsEnabled = !isFullSize;
                foreach (var item in graphicItems) item.IsEnabled = timeline.IsVisible;
                foreach (var item in clipItems) item.IsEnabled = clipTimeline.IsVisible;
                areaBar.RowSpan(isFullSize ? 3 : 1);
            }
            vm.Document.InputCompleting += () => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            vm.OpenAreaChanged += UpdateArea;
            // Undo can also change it
            vm.Document.CompositionOpened += UpdateArea;
            UpdateArea();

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

        private static MenuItem CreateItem(string text, string gesture, Action action)
        {
            var item = new MenuItem { Header = text, InputGesture = KeyGesture.Parse(gesture) };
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
                if (vm.OpenArea == Area.Files) action ??= isCommand ? null : files.GetCommand(e.Key, isShift);
                else if (vm.OpenArea == Area.Soundbooth) action ??= isCommand || isAlt ? null : soundbooth.GetCommand(e.Key);
                else if (vm.OpenArea == Area.Director) action ??= isCommand || isAlt ? null : director.GetCommand(e.Key, isShift);
                else if (vm.IsCompositionVisible) action ??= isCommand ? GetEditCommand(e.Key, isShift) : GetTimelineCommand(e.Key, isShift, isAlt);
            }

            if (action is null) return;
            action();
            e.Handled = true;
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

        // The passage that is being recorded has to stay
        private void Undo()
        {
            if (!vm.Soundbooth.IsRecording) vm.Document.Undo();
        }

        private void Redo()
        {
            if (!vm.Soundbooth.IsRecording) vm.Document.Redo();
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
                Key.Space => vm.Playback.TogglePlaying,
                Key.S when vm.Compositions.IsVideo => vm.Clips.Split,
                Key.V when !isAlt && vm.Compositions.IsVideo => () => vm.Clips.Use(ClipTool.Select),
                Key.E when !isAlt && vm.Compositions.IsVideo => () => vm.Clips.Use(ClipTool.Edit),
                Key.Left when isAlt => () => Nudge(-step),
                Key.Right when isAlt => () => Nudge(step),
                Key.Left or Key.PageUp => () => vm.Playback.GoTo(vm.Playback.CurrentFrame - step),
                Key.Right or Key.PageDown => () => vm.Playback.GoTo(vm.Playback.CurrentFrame + step),
                Key.Home => () => vm.Playback.GoTo(0),
                Key.End => () => vm.Playback.GoTo(vm.Document.Project.Length - 1),
                Key.J => () => vm.Timeline.GoToNextPoint(false),
                Key.K => () => vm.Timeline.GoToNextPoint(true),
                Key.F9 => () => vm.Keyframes.SetEasing(Easing.EaseInOut),
                Key.Delete or Key.Back => Delete,
                Key.X when !isAlt => Delete,
                Key.R when vm.Compositions.IsVideo => vm.Clips.ToggleRippling,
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
