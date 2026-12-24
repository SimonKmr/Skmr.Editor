using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    internal class MainView : UserControl
    {
        private static readonly FilePickerFileType projectFileType = new("Motion Graphics project") { Patterns = ["*.skmg"] };

        private readonly MainViewModel vm;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch stopwatch = new();
        private readonly Button playButton;
        private int playStart;
        private bool isClosing;

        public bool IsPlaying => timer.IsEnabled;

        private Window Window => (Window)TopLevel.GetTopLevel(this)!;

        public MainView(MainViewModel vm)
        {
            this.vm = vm;
            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Input, (_, _) => Advance());
            timer.Stop();
            playButton = Palette.CreateButton("▶", "Play or stop (Space)", TogglePlaying);

            Background = Palette.Border;
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("140,1,420,1,*"),
                RowDefinitions = new RowDefinitions("32,1,*,4,300"),
                Children =
                {
                    CreateToolbar().Row(0).ColSpan(5),
                    new ElementListControl(vm).Row(2).Col(0),
                    new ElementControl(vm).Row(2).Col(2),
                    new PreviewControl(vm).Row(2).Col(4),
                    new GridSplitter { Background = Palette.Border, ResizeDirection = GridResizeDirection.Rows, Focusable = false }.Row(3).ColSpan(5),
                    new TimelineControl(vm).Row(4).ColSpan(5),
                },
            };

            vm.Changed += _ => UpdateTitle();
            AttachedToVisualTree += (_, _) =>
            {
                // On the window, so that the keys work wherever the focus is
                Window.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
                Window.Closing += OnClosing;
                UpdateTitle();
            };
        }

        private Panel CreateToolbar()
        {
            var export = CreateItem("_Export video…", "Ctrl+M", Export);
#if !ENGINE
            export.IsEnabled = false;
            export.Header = "Export video (Skmr.Editor.Engine was not found when this program was built)";
#endif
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
                            CreateItem("_Undo", "Ctrl+Z", vm.Undo),
                            CreateItem("_Redo", "Ctrl+Y", vm.Redo),
                            new Separator(),
                            CreateItem("_Copy keyframes", "Ctrl+C", vm.CopyKeyframes),
                            CreateItem("_Paste keyframes", "Ctrl+V", vm.PasteKeyframes),
                            CreateItem("Select _all keyframes", "Ctrl+A", vm.SelectAllKeyframes),
                            CreateItem("_Easy ease", "F9", () => vm.SetEasing(Easing.EaseInOut)),
                            new Separator(),
                            CreateItem("_Duplicate layer", "Ctrl+D", vm.DuplicateLayer),
                            CreateItem("De_lete", "Delete", Delete),
                        },
                    },
                },
            };

            var transport = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    Palette.CreateButton("|◀", "First frame (Home)", () => vm.GoTo(0)),
                    Palette.CreateButton("◀|", "Previous keyframe or layer border (J)", () => vm.GoToNextPoint(false)),
                    playButton,
                    Palette.CreateButton("|▶", "Next keyframe or layer border (K)", () => vm.GoToNextPoint(true)),
                    Palette.CreateButton("▶|", "Last frame (End)", () => vm.GoTo(vm.Project.Length - 1)),
                },
            };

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
            var name = vm.FilePath is null ? "Untitled" : Path.GetFileNameWithoutExtension(vm.FilePath);
            window.Title = $"{name}{(vm.HasUnsavedChanges ? "*" : "")} - Motion Graphics";
        }

        #region Playing

        public void TogglePlaying()
        {
            if (IsPlaying)
            {
                timer.Stop();
            }
            else
            {
                playStart = vm.CurrentFrame >= vm.Project.Length - 1 ? 0 : vm.CurrentFrame;
                vm.GoTo(playStart);
                stopwatch.Restart();
                timer.Start();
            }
            playButton.Content = IsPlaying ? "■" : "▶";
        }

        // Follows the clock and leaves out frames when drawing takes too long
        private void Advance()
        {
            var frame = playStart + (int)(stopwatch.Elapsed.TotalSeconds * vm.Project.Fps);
            vm.GoTo(frame % vm.Project.Length);
        }

        #endregion

        #region Keyboard

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            var isCommand = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            var isShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var isAlt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

            Action? action = isCommand ? GetFileCommand(e.Key, isShift) : null;

            // Everything else belongs to the control in which text is entered or an item is chosen
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (focused is not (TextBox or ComboBox or ComboBoxItem or MenuItem))
            {
                action ??= isCommand ? GetEditCommand(e.Key, isShift) : GetTimelineCommand(e.Key, isShift, isAlt);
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
            Key.M => Export,
            _ => null,
        };

        private Action? GetEditCommand(Key key, bool isShift) => key switch
        {
            Key.Z when isShift => vm.Redo,
            Key.Z => vm.Undo,
            Key.Y => vm.Redo,
            Key.C => vm.CopyKeyframes,
            Key.V => vm.PasteKeyframes,
            Key.A => vm.SelectAllKeyframes,
            Key.D => vm.DuplicateLayer,
            _ => null,
        };

        private Action? GetTimelineCommand(Key key, bool isShift, bool isAlt)
        {
            var step = isShift ? 10 : 1;
            return key switch
            {
                Key.Space => TogglePlaying,
                Key.Left when isAlt => () => vm.NudgeKeyframes(-step),
                Key.Right when isAlt => () => vm.NudgeKeyframes(step),
                Key.Left or Key.PageUp => () => vm.GoTo(vm.CurrentFrame - step),
                Key.Right or Key.PageDown => () => vm.GoTo(vm.CurrentFrame + step),
                Key.Home => () => vm.GoTo(0),
                Key.End => () => vm.GoTo(vm.Project.Length - 1),
                Key.J => () => vm.GoToNextPoint(false),
                Key.K => () => vm.GoToNextPoint(true),
                Key.F9 => () => vm.SetEasing(Easing.EaseInOut),
                Key.Delete or Key.Back => Delete,
                _ => null,
            };
        }

        /// <summary>Selected keyframes come first, otherwise the layer is deleted.</summary>
        private void Delete()
        {
            if (vm.SelectedKeyframes.Count > 0) vm.DeleteKeyframes();
            else vm.DeleteLayer();
        }

        #endregion

        #region Files

        /// <summary>Completes the input in a text box, which otherwise only happens when it loses the focus.</summary>
        private void CompleteInput()
        {
            Window.FocusManager?.ClearFocus();
            vm.Commit();
        }

        /// <returns>false when the user wants to continue with the current project</returns>
        private async Task<bool> ConfirmDiscard()
        {
            CompleteInput();
            if (!vm.HasUnsavedChanges) return true;

            return await Dialogs.Show(Window, "Unsaved changes", "Do you want to save the changes to the project?", "Save", "Don't save", "Cancel") switch
            {
                0 => await Save(false),
                1 => true,
                _ => false,
            };
        }

        private async void New()
        {
            if (await ConfirmDiscard()) vm.New();
        }

        private async void Open()
        {
            if (!await ConfirmDiscard()) return;

            var files = await Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [projectFileType] });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not string path) return;

            try
            {
                vm.Open(Project.Load(await File.ReadAllTextAsync(path)), path);
            }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
            {
                await Dialogs.Show(Window, "Open", e.Message, "OK");
            }
        }

        private async Task<bool> Save(bool selectPath)
        {
            CompleteInput();
            var path = vm.FilePath;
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

            try
            {
                await File.WriteAllTextAsync(path, vm.Project.Save());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Dialogs.Show(Window, "Save", e.Message, "OK");
                return false;
            }
            vm.MarkAsSaved(path);
            return true;
        }

        private async void OnClosing(object? sender, WindowClosingEventArgs e)
        {
            if (isClosing) return;
            CompleteInput();
            if (!vm.HasUnsavedChanges) return;

            e.Cancel = true;
            if (!await ConfirmDiscard()) return;
            isClosing = true;
            Window.Close();
        }

        private async void Export()
        {
#if ENGINE
            CompleteInput();
            if (IsPlaying) TogglePlaying();
            await new ExportWindow(Project.Load(vm.Project.Save()), vm.FilePath).ShowDialog(Window);
#else
            await Task.CompletedTask;
#endif
        }

        #endregion
    }
}
