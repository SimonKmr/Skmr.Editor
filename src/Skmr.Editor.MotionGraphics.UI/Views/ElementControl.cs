using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SkiaSharp;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Element;
using Skmr.Editor.MotionGraphics.UI.Views.Explorer;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Explorer;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Shows all properties of the selected layer, or of the selected clip of the video.</summary>
    internal class ElementControl : UserControl
    {
        private readonly MainViewModel vm;
        private readonly StackPanel panel = new() { Margin = new(0, 0, 0, 8) };
        private readonly List<Action> refreshActions = [];
        private readonly bool isClip;
        private readonly Button edit;
        private readonly CompositionControl? format;
        private Layer? shown;
        private bool isRebuilding;
        private string shownContent = "";

        /// <summary>Free space at the right side</summary>
        public const double ScrollBarWidth = 16;

        /// <param name="isClip">For the video, otherwise for motion graphics</param>
        public ElementControl(MainViewModel vm, bool isClip = false)
        {
            this.vm = vm;
            this.isClip = isClip;
            if (isClip) format = new CompositionControl(vm.Document, vm.Compositions);
            Background = Palette.Background;
            // The scroll bar becomes wider below the mouse, it would cover the buttons at the end of the rows
            panel.Margin = new(0, 0, ScrollBarWidth, 0);
            // Always visible at the lower edge, no matter how many settings there are
            edit = Palette.CreateButton("Edit in Motion Graphics", "Changes apply everywhere it is used", () =>
            {
                if (shown?.Element is Graphic graphic) vm.EditGraphic(graphic);
            });
            edit.Background = Palette.Item;
            edit.Height = 32;
            edit.HorizontalAlignment = HorizontalAlignment.Stretch;
            edit.VerticalContentAlignment = VerticalAlignment.Center;
            edit.Margin = new(12);
            DockPanel.SetDock(edit, Dock.Bottom);
            Content = new DockPanel { Children = { edit, new ScrollViewer { Content = LimitWidth(panel) } } };

            vm.Document.Changed += change =>
            {
                // Only one of both is visible
                if (vm.Compositions.IsVideo != isClip) return;
                // The controls of a clip keep the focus as long as there are no other ones
                if (shown != vm.Layers.Selected || change.HasFlag(Change.Structure) && (!isClip || shown is null || GetContent(shown) != shownContent)) Rebuild();
                else foreach (var refresh in refreshActions) refresh();
            };
            Rebuild();
        }

        /// <summary>In wide panels the values stay close to their names.</summary>
        public static Grid LimitWidth(Control content) => new()
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star) { MaxWidth = 436 } },
            Children = { content },
        };

        private void AddFade(Layer clip, bool isStart)
        {
            var editor = new EasingEditor(isStart ? "Fade at the start" : "Fade at the end", isFade: true);
            editor.ValueChanged += x => vm.Clips.SetFadeEasing(clip, isStart, x);
            // The values are already shown
            editor.Completed += () =>
            {
                if (!isRebuilding) vm.Document.Commit();
            };
            void Refresh()
            {
                var easing = vm.Clips.GetFadeEasing(clip, isStart);
                editor.IsVisible = easing is not null;
                if (easing is not null) editor.Show(vm.Clips.HasTransition(clip, isStart) ? isStart ? "From the previous clip to this one" : "From this clip to the next one"
                    : isStart ? "The clip fades in" : "The clip fades out", easing);
            }
            refreshActions.Add(Refresh);
            Refresh();
            panel.Children.Add(editor);
        }

        private void Rebuild()
        {
            // A curve that is being dragged completes its edit when it is removed, which belongs to the one that is happening now
            isRebuilding = true;
            panel.Children.Clear();
            isRebuilding = false;
            refreshActions.Clear();
            shown = vm.Compositions.IsVideo == isClip ? vm.Layers.Selected : null;
            edit.IsVisible = isClip && shown?.Element is Graphic;

            if (shown is null)
            {
                panel.Children.Add(Palette.CreateTitle(isClip ? "No clip is selected" : "No layer is selected"));
                if (format is not null) panel.Children.Add(format);
                return;
            }

            var clip = shown;
            shownContent = GetContent(shown);
            var title = Palette.CreateTitle(isClip ? GetClipTitle(shown) : shown.Name == shown.Type ? shown.Name : $"{shown.Name} ({shown.Type})");
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            panel.Children.Add(title);
            if (isClip) refreshActions.Add(() => title.Text = GetClipTitle(clip));
            foreach (var property in shown.Properties)
            {
                switch (property)
                {
                    case AnimatedProperty animated: AddAnimated(shown, animated); break;
                    case ListProperty list: AddList(shown, list); break;
                    // Clips fill the picture, and their file is chosen in the explorer
                    case SettingProperty { Name: "HorizontalAlignment" or "VerticalAlignment" or "VideoPath" or "ImagePath" or "AudioPath" } when isClip: break;
                    case SettingProperty { Name: nameof(Graphic.Text) } when !IsUsed(shown, TemplateContent.TextPlaceholder): break;
                    case SettingProperty { Name: nameof(Graphic.Picture) } when !IsUsed(shown, TemplateContent.PicturePlaceholder): break;
                    case SettingProperty setting: AddRow(setting.Name, CreateSetting(shown, setting)); break;
                }
            }
            if (!isClip) return;
            AddTimes(shown);
            AddFade(shown, isStart: true);
            AddFade(shown, isStart: false);
        }

        /// <returns>Everything that decides which controls there are</returns>
        private string GetContent(Layer clip) => clip.Element is not Graphic graphic ? "" : string.Join("\n", vm.Compositions.Insertable.Select(x => x.Name)
            .Prepend(graphic.Composition).Prepend($"{IsUsed(clip, TemplateContent.TextPlaceholder)} {IsUsed(clip, TemplateContent.PicturePlaceholder)}"));

        private string GetClipTitle(Layer clip)
        {
            var title = vm.Clips.GetTitle(clip);
            return clip.Element is Graphic graphic && graphic.Composition != title ? $"{title} ({graphic.Composition})" : title;
        }

        private void AddTimes(Layer clip)
        {
            var start = new TimeBox();
            var duration = new TimeBox();
            start.Completed += x =>
            {
                vm.Clips.Move(clip, clip.Track!, x);
                vm.Clips.CompleteEdit();
            };
            duration.Completed += x =>
            {
                var end = clip.Start + Math.Max(1, x);
                if (vm.Clips.IsRippling && vm.Clips.CreateRippleTrim(clip, isStart: false) is RippleTrim ripple) vm.Clips.Trim(ripple, end);
                else vm.Clips.Trim(clip, end: end);
                vm.Clips.CompleteEdit();
            };
            ToolTip.SetTip(start, "Hours, minutes, seconds and frames");
            ToolTip.SetTip(duration, "Hours, minutes, seconds and frames");
            AddRow("Start", start);
            AddRow("Duration", duration);
            void Refresh()
            {
                start.Show(clip.Start, vm.Document.Project.Fps);
                duration.Show(clip.End - clip.Start, vm.Document.Project.Fps);
            }
            refreshActions.Add(Refresh);
            Refresh();
            AddFadeLength(clip, isStart: true);
            AddFadeLength(clip, isStart: false);
        }

        private void AddFadeLength(Layer clip, bool isStart)
        {
            var box = new TimeBox();
            ToolTip.SetTip(box, "Hours, minutes, seconds and frames. You can also drag the handle in the upper corner of the clip");
            box.Completed += x =>
            {
                vm.Clips.SetFadeLength(clip, isStart, x);
                vm.Clips.CompleteEdit();
            };
            var row = AddRow(isStart ? "Fade in" : "Fade out", box);
            void Refresh()
            {
                // The overlap decides how long a fade between two clips is
                row.IsVisible = !vm.Clips.HasTransition(clip, isStart);
                box.Show(vm.Clips.GetFadeLength(clip, isStart), vm.Document.Project.Fps);
            }
            refreshActions.Add(Refresh);
            Refresh();
        }

        // A graphic only shows the content for which there is a place in its composition
        private bool IsUsed(Layer layer, string placeholder) => layer.Element is not Graphic graphic
            || vm.Document.Project.FindTemplate(graphic.Composition) is Composition composition && TemplateContent.IsUsed(composition, placeholder);

        private PropertyRow AddRow(string name, Control editor)
        {
            var row = new PropertyRow(name, editor) { Margin = new(4, 0) };
            panel.Children.Add(row);
            return row;
        }

        private void AddAnimated(Layer layer, AnimatedProperty property)
        {
            var row = new AnimatedPropertyRow(vm, layer, property) { Margin = new(4, 0) };
            panel.Children.Add(row);
            refreshActions.Add(row.Refresh);
        }

        private void AddList(Layer layer, ListProperty list)
        {
            foreach (var item in list.Items) AddAnimated(layer, item);

            void Resize(int count)
            {
                list.Resize(count);
                vm.Document.Commit();
                vm.Document.Notify(Change.Values | Change.Structure);
            }

            var remove = Palette.CreateButton("−", "Remove the last one", () => Resize(list.Items.Count - 1));
            remove.IsEnabled = list.Items.Count > ListProperty.MinimumCount;
            var add = Palette.CreateButton("+", "Add another one", () => Resize(list.Items.Count + 1));
            AddRow($"Number of {list.Name}", new StackPanel { Orientation = Orientation.Horizontal, Children = { remove, add } });
        }

        #region Settings

        private Control CreateSetting(Layer layer, SettingProperty setting)
        {
            void Set(object? value)
            {
                setting.Value = value;
                vm.Document.Notify(Change.Values);
            }

            void SetAndCommit(object? value)
            {
                if (Equals(setting.Value, value)) return;
                Set(value);
                vm.Document.Commit();
            }

            var type = Nullable.GetUnderlyingType(setting.Type) ?? setting.Type;

            if (type.IsEnum)
            {
                var box = Palette.CreateComboBox();
                box.ItemsSource = Enum.GetValues(type);
                box.SelectedItem = setting.Value;
                box.SelectionChanged += (_, _) => SetAndCommit(box.SelectedItem);
                return box;
            }

            if (type == typeof(bool))
            {
                var box = new CheckBox { IsChecked = setting.Value as bool?, MinWidth = 0, Margin = new(0, -5), Focusable = false };
                box.IsCheckedChanged += (_, _) => SetAndCommit(box.IsChecked == true);
                return box;
            }

            if (type == typeof(float))
            {
                var box = new NumberBox { Width = 60, Minimum = 0, Step = setting.Name is nameof(Video.VideoStart) or nameof(Graphic.GraphicStart) or nameof(Audio.AudioStart) ? 0.05 : 1, Value = System.Convert.ToDouble(setting.Value) };
                box.ValueChanged += x =>
                {
                    if (isClip && setting.Name is nameof(Video.VideoStart) or nameof(Audio.AudioStart))
                    {
                        vm.Clips.SetSourceStart(layer, (float)x);
                        vm.Document.Notify(Change.Values);
                    }
                    else Set((float)x);
                };
                box.Completed += vm.Document.Commit;

                // The timeline can change it as well
                refreshActions.Add(() => box.Value = System.Convert.ToDouble(setting.Value));
                return box;
            }

            if (type == typeof(RGBA))
            {
                var color = (RGBA)setting.Value!;
                var box = new ColorBox { Value = [color.r, color.g, color.b, color.a] };
                box.ValueChanged += x => Set(new RGBA((byte)x[0], (byte)x[1], (byte)x[2], (byte)x[3]));
                box.Completed += vm.Document.Commit;
                return box;
            }

            if (layer.Element is Graphic graphic && setting.Name == nameof(Graphic.Composition)) return CreateCompositionList(layer, graphic);
            if (setting.Name == "Font") return CreateFontList(setting, SetAndCommit);

            return CreateText(layer, setting, Set);
        }

        private Control CreateCompositionList(Layer layer, Graphic graphic)
        {
            var box = Palette.CreateComboBox();
            // The current one can be missing in a damaged project
            box.ItemsSource = vm.Compositions.Insertable.Select(x => x.Name).Append(graphic.Composition).Distinct().ToArray();
            box.SelectedItem = graphic.Composition;
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedItem is not string name || name == graphic.Composition) return;
                var project = vm.Document.Project;
                var oldLength = project.FindTemplate(graphic.Composition)?.Length ?? 0;
                graphic.Composition = name;
                project.FitGraphic(project.Current, layer, oldLength);
                project.UpdateClips();
                vm.Document.Commit();
                // Another one can have other placeholders
                vm.Document.Notify(Change.Values | Change.Structure);
            };
            var edit = Palette.CreateButton("Edit", "Opens it, changes apply everywhere it is used", () => vm.EditGraphic(graphic));
            edit.Background = Palette.Item;
            edit.IsVisible = !isClip;
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { edit, box } };
        }

        // The dialog for files shows nothing in the font folder of Windows, therefore installed fonts are listed here
        private static Control CreateFontList(SettingProperty setting, Action<object?> set)
        {
            const string defaultFont = "Default";
            var current = setting.Value as string ?? "";

            // The project can use a font that is not installed on this computer
            var fonts = SKFontManager.Default.FontFamilies.Append(current).Where(x => x.Length > 0)
                .Distinct().Order(StringComparer.CurrentCultureIgnoreCase).Prepend(defaultFont).ToArray();

            var box = Palette.CreateComboBox();
            box.Width = 230;
            box.MaxDropDownHeight = 400;
            box.ItemsSource = fonts;
            box.SelectedItem = current.Length == 0 ? defaultFont : current;
            box.SelectionChanged += (_, _) => set(box.SelectedIndex <= 0 ? "" : box.SelectedItem);
            return box;
        }

        private void ShowPictures(Control owner, string selected, Action<string> use, Action browse)
        {
            var flyout = new ChooserFlyout { Placement = PlacementMode.LeftEdgeAlignedTop };
            var explorer = new PictureExplorer(vm, selected, path =>
            {
                flyout.Complete();
                use(path);
            }, () =>
            {
                flyout.Hide();
                browse();
            });
            flyout.Closed += (_, _) => explorer.Dispose();
            flyout.Content = new ExplorerView(explorer, ExplorerLayout.Tiles) { Width = 366, Height = 380 };
            flyout.ShowAt(owner);
        }

        private Control CreateText(Layer layer, SettingProperty setting, Action<object?> set)
        {
            var isFile = setting.Name is "FontFile" or "ImagePath" or "VideoPath" or nameof(Graphic.Picture);
            var box = new TextBox
            {
                Text = setting.Value as string,
                FontSize = 11,
                MinHeight = 0,
                Height = 22,
                Width = (isFile ? 190 : 230) - (isClip ? 60 : 0),
                Padding = new(5, 1),
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            box.TextChanged += (_, _) =>
            {
                // Files are only opened when the path is complete
                if (!isFile && box.Text != setting.Value as string) set(box.Text ?? "");
            };

            void Apply()
            {
                var text = box.Text ?? "";
                if (text != setting.Value as string)
                {
                    if (setting.Name == "VideoPath" && text.Length > 0)
                    {
                        _ = vm.Layers.SetVideo(layer, text);
                        return;
                    }
                    set(text);
                }
                vm.Document.Commit();
            }
            box.LostFocus += (_, _) => Apply();
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) Apply();
            };
            if (!isFile) return box;

            async void Browse()
            {
                var filter = setting.Name switch
                {
                    "ImagePath" or nameof(Graphic.Picture) => new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif"] },
                    "VideoPath" => FileTypes.Videos,
                    _ => new FilePickerFileType("Fonts") { Patterns = ["*.ttf", "*.otf", "*.ttc"] },
                };
                var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [filter] });
                if (files.Count == 0 || files[0].TryGetLocalPath() is not string path) return;
                Use(path);
            }
            void Use(string path)
            {
                box.Text = path;
                Apply();
            }
            var isPicture = setting.Name is "ImagePath" or nameof(Graphic.Picture);
            Button browse = null!;
            browse = Palette.CreateButton("…", isPicture ? "Choose one of the pictures in Files, or another one" : "Choose a file", () =>
            {
                if (isPicture) ShowPictures(browse, setting.Value as string ?? "", Use, Browse);
                else Browse();
            });
            browse.Background = Palette.Item;
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { box, browse } };
        }

        #endregion
    }
}
