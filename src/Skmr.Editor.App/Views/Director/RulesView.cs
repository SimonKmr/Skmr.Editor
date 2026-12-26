using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Skmr.Editor.App.Directing;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.Director.Rules;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Text;
using Skmr.Editor.UI.Components;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Skmr.Editor.App.Views.Director
{
    /// <summary>The rules as text, with their errors and what they find in the videos</summary>
    internal class RulesView : UserControl
    {
        private const double CurveWidth = 220;

        // Below it the buttons get their own row
        private const double WideWidth = 640;

        private const string OpenItem = "Open…";
        private static readonly FilePickerFileType fileType = new("Rules") { Patterns = ["*." + RulesViewModel.Extension] };

        private readonly MainViewModel main;
        private readonly RulesViewModel vm;
        private readonly TextEditor editor;
        private readonly ComboBox sources = Palette.CreateComboBox();
        private readonly TextBlock status = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Button fix = Palette.CreateButton("", "Replaces the wrong word", () => { });
        private readonly MenuFlyout curves = new();
        private bool isUpdating;

        public RulesView(MainViewModel main)
        {
            (this.main, vm) = (main, main.Director.Rules);
            editor = new TextEditor(new RuleLanguage(), TextTheme.Code)
            {
                HasLineNumbers = true,
                HighlightsCaretLine = true,
                Hint = "Without a scene, everything in the videos can fill the gaps.",
                Complete = Complete,
            };
            editor.Document.Text = vm.File.Text;
            editor.Document.Changed += _ =>
            {
                if (!isUpdating) vm.Edit(editor.Document.Text);
            };
            editor.LostFocus += (_, _) => vm.Commit();

            sources.Width = double.NaN;
            sources.Height = 26;
            sources.FontSize = 12;
            sources.HorizontalAlignment = HorizontalAlignment.Stretch;
            sources.SelectionChanged += (_, _) =>
            {
                if (!isUpdating && sources.SelectedItem is SourceItem item) Choose(item);
            };
            sources.DropDownClosed += (_, _) => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            var save = Palette.CreateButton("Save as…", "Saves the rules as a file, so that other projects can use them", Save);
            save.Background = Palette.Item;

            fix.Background = Palette.Item;
            fix.Margin = new(6, 0);
            fix.Click += (_, _) => Fix();
            status.PointerPressed += (_, e) =>
            {
                if (Problems.Count == 0) return;
                editor.MoveTo(GetRange(Problems[0]).Start);
                editor.Focus();
                e.Handled = true;
            };

            var filters = new MenuFlyout();
            foreach (var filter in RuleFile.Filters)
            {
                var item = new MenuItem { Header = $"{filter.Name}: {filter.Description}" };
                item.Click += (_, _) => Insert($"{filter.Name}({filter.Example})", () => RuleInsert.CreateFilter(vm.File, filter, editor.Caret.Line));
                filters.Items.Add(item);
            }
            Button CreateMenu(string name, string toolTip, MenuFlyout menu)
            {
                var button = Palette.CreateButton(name + "  ⌄", toolTip, () => { });
                button.Flyout = menu;
                return button;
            }
            var insert = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center }.With(
                new TextBlock { Text = "Insert", FontSize = 12, Foreground = Palette.DimText, VerticalAlignment = VerticalAlignment.Center },
                CreateMenu("Curve", "A value of the analysis", curves),
                CreateMenu("Filter", "Changes the track at the caret", filters),
                Palette.CreateButton("Variable", "A value with a slider in the settings", () => Insert(RuleInsert.CreateVariable(vm.File))),
                Palette.CreateButton("Scene", "Everything above 0 in a track can be used", () => Insert(RuleInsert.CreateScene(vm.File))));
            foreach (var button in insert.Children.OfType<Button>()) button.Background = Palette.Item;

            // The button is directly behind the message, which is cut off if there is not enough space
            var problem = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 24, HorizontalAlignment = HorizontalAlignment.Left, Children = { status.Col(0), fix.Col(1) } };
            var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 4, ColumnSpacing = 12, Children = { problem, insert } };
            SizeChanged += (_, _) =>
            {
                var isWide = Bounds.Width >= WideWidth;
                Grid.SetColumnSpan(problem, isWide ? 1 : 2);
                Grid.SetColumn(insert, isWide ? 1 : 0);
                Grid.SetColumnSpan(insert, isWide ? 1 : 2);
                Grid.SetRow(insert, isWide ? 0 : 1);
            };

            Background = Palette.Track;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*,Auto"),
                Children =
                {
                    new Border
                    {
                        Background = Palette.Background,
                        Padding = new(16, 6, 12, 6),
                        Child = new Grid
                        {
                            ColumnDefinitions = new ColumnDefinitions { new(1, GridUnitType.Star) { MaxWidth = 260 }, new(GridLength.Auto) },
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            Children = { sources.Col(0), save.Col(1) },
                        },
                    }.Row(0),
                    editor.View.Row(1),
                    new Border { Background = Palette.Background, Padding = new(16, 6, 12, 6), Child = footer }.Row(2),
                },
            };
            save.Margin = new(8, 0, 0, 0);

            vm.Changed += Update;
            vm.Replaced += isOther =>
            {
                isUpdating = true;
                if (isOther) editor.Document.Text = vm.File.Text;
                else editor.Document.Update(vm.File.Text);
                isUpdating = false;
                Update();
            };
            // The notes belong to the selected video
            main.Director.ExampleChanged += UpdateNotes;
            Update();
        }

        private void Update()
        {
            isUpdating = true;
            SourceItem[] items = [.. RulePresets.All.Select(x => new SourceItem(x.Source)), .. vm.IsPreset ? Array.Empty<SourceItem>() : [new(vm.Source)], new(null)];
            var selected = Array.FindIndex(items, x => x.Source == vm.Source);
            items[selected] = items[selected] with { IsChanged = vm.IsChanged };
            if (sources.ItemsSource is not SourceItem[] old || !old.SequenceEqual(items)) sources.ItemsSource = items;
            sources.SelectedIndex = selected;
            isUpdating = false;

            if (curves.Items.Count != vm.Data.Count || curves.Items.OfType<MenuItem>().Zip(vm.Data).Any(x => x.First.Tag != (object)x.Second))
            {
                curves.Items.Clear();
                foreach (var data in vm.Data)
                {
                    var item = new MenuItem { Header = Palette.Escape(data.Expression), Tag = data };
                    item.Click += (_, _) => Insert(data.Expression, () => RuleInsert.CreateTrack(vm.File, data, editor.Caret.Line));
                    curves.Items.Add(item);
                }
            }

            // In between, the editor can still have the previous text
            if (editor.Document.Text != vm.File.Text) return;
            UpdateStatus();
            editor.Marks = [.. vm.File.Problems.Select(x => new TextMark(GetRange(x), x.Message))];
            UpdateNotes();
        }

        private static TextRange GetRange(Problem problem)
        {
            var start = new TextPosition(problem.Position.Line - 1, problem.Position.Column - 1);
            return new TextRange(start, start with { Column = start.Column + problem.Length });
        }

        #region Files

        /// <param name="Source">null opens a file</param>
        private record SourceItem(string? Source, bool IsChanged = false)
        {
            public override string ToString()
                => Source is null ? OpenItem : (RulePresets.Find(Source) is null ? Path.GetFileNameWithoutExtension(Source) : Source) + (IsChanged ? " (changed)" : "");
        }

        private async void Choose(SourceItem item)
        {
            if (item.Source == vm.Source) return;
            if (item.Source is not null && RulePresets.Find(item.Source) is { } preset)
            {
                vm.Choose(preset);
                return;
            }
            // Shows the current one again
            Update();
            if (TopLevel.GetTopLevel(this) is not Window window) return;
            var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [fileType] });
            if (files.FirstOrDefault()?.TryGetLocalPath() is string path) await Try(window, () => vm.Open(path), "The rules could not be opened");
        }

        private async void Save()
        {
            if (TopLevel.GetTopLevel(this) is not Window window) return;
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = vm.IsPreset ? "My rules" : Path.GetFileNameWithoutExtension(vm.Source),
                DefaultExtension = RulesViewModel.Extension,
                FileTypeChoices = [fileType],
            });
            if (file?.TryGetLocalPath() is string path) await Try(window, () => vm.Save(path), "The rules could not be saved");
        }

        private static async System.Threading.Tasks.Task Try(Window window, Action action, string title)
        {
            try
            {
                action();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Dialogs.Show(window, title, e.Message, "OK");
            }
        }

        #endregion

        #region Editing

        private TextCompletions Complete(TextPosition position)
        {
            var result = vm.File.Complete(position.Line, position.Column);
            return new TextCompletions(new(position with { Column = result.StartColumn }, position with { Column = result.EndColumn }),
                [.. result.Items.Select(x => new TextCompletion(x.Text, x.Description, x.Argument))]);
        }

        /// <param name="text">Is only inserted if it can stand at the caret</param>
        /// <param name="create">Otherwise</param>
        private void Insert(string text, Func<RuleInsert> create)
        {
            var result = Complete(editor.Caret);
            var word = editor.Document.GetText(result.Range);
            // Behind the beginning of a word, but neither instead of a complete one nor directly in front of another value
            var following = editor.Document.Lines[editor.Caret.Line][editor.Caret.Column..].TrimStart();
            var isPossible = editor.Selection.IsEmpty && result.Range.End == editor.Caret && result.Items.Any(x => x.Text == text) && result.Items.All(x => x.Text != word)
                && (following.Length == 0 || "|<>=!&+-*/),{".Contains(following[0]));
            if (isPossible)
            {
                editor.Document.EndTyping();
                editor.MoveTo(editor.Document.Replace(result.Range, text));
                editor.Focus();
            }
            else Insert(create());
        }

        private void Insert(RuleInsert insert)
        {
            var document = editor.Document;
            var isEnd = insert.Line >= document.Lines.Count;
            var start = isEnd ? document.End : new TextPosition(insert.Line, 0);
            var text = isEnd ? "\n" + insert.Text : insert.Text + "\n";
            document.EndTyping();
            document.Replace(new TextRange(start, start), text);

            // A short name can also be a part of the word before it
            var index = Regex.Match(text, $@"(?<!\w){Regex.Escape(insert.Argument)}(?!\w)") is { Success: true } match ? match.Index : text.IndexOf(insert.Argument, StringComparison.Ordinal);
            // The argument of a filter is behind its name, which can contain the same characters
            if (text.LastIndexOf('(') is var arguments and >= 0 && text.IndexOf(insert.Argument, arguments, StringComparison.Ordinal) is var later and >= 0) index = later;
            var before = text[..index];
            var line = before.LastIndexOf('\n');
            var position = line < 0 ? start with { Column = start.Column + index } : new TextPosition(start.Line + before.Count(x => x == '\n'), index - line - 1);
            editor.MoveTo(position);
            editor.MoveTo(position with { Column = position.Column + insert.Argument.Length }, true);
            editor.Focus();
        }

        private void Fix()
        {
            if (Problems is not [{ Suggestion: { } suggestion } problem, ..]) return;
            editor.Document.EndTyping();
            editor.MoveTo(editor.Document.Replace(GetRange(problem), suggestion));
            editor.Focus();
        }

        #endregion

        #region Results

        // Errors are more important
        private IReadOnlyList<Problem> Problems => vm.File.Problems.Count > 0 ? vm.File.Problems : vm.File.Warnings;

        private void UpdateStatus()
        {
            var problems = Problems;
            var isWarning = vm.File.Problems.Count == 0;
            fix.IsVisible = problems is [{ Suggestion: not null }, ..];
            status.Inlines!.Clear();
            if (problems.Count == 0)
            {
                status.Inlines.Add(new Run("✓  No errors") { Foreground = Palette.GraphicAccent });
                ToolTip.SetTip(status, null);
                status.Cursor = null;
                return;
            }
            var (position, message, suggestion) = (problems[0].Position, problems[0].Message, problems[0].Suggestion);
            if (suggestion is not null)
            {
                fix.Content = Palette.Escape(suggestion);
                message = message[..message.LastIndexOf($" '{suggestion}'", StringComparison.Ordinal)];
            }
            status.Inlines.Add(new Run((isWarning ? "warning" : "error") is var kind && problems.Count == 1 ? $"1 {kind}" : $"{problems.Count} {kind}s") { Foreground = isWarning ? Palette.Snap : Palette.Error });
            status.Inlines.Add(new Run($"   {position}  {message}") { Foreground = Palette.Text });
            status.Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(status, string.Join("\n", problems));
        }

        // The selected video, or any other one so that something can be seen
        private VideoViewModel? ShownVideo
        {
            get
            {
                var selected = main.Director.SelectedVideo;
                return selected?.Analysis is not null ? selected : main.Videos.Videos.FirstOrDefault(x => x.Analysis is not null);
            }
        }

        private void UpdateNotes()
        {
            if (editor.Document.Text != vm.File.Text) return;
            var video = ShownVideo;
            var result = video is null ? null : vm.Get(video);
            var isOld = vm.File.Problems.Count > 0;
            var notes = new List<TextNote>();
            foreach (var definition in vm.File.Definitions)
            {
                var line = definition.Line - 1;
                switch (definition.Kind)
                {
                    case DefinitionKind.Variable when vm.File.Variables.FirstOrDefault(x => x.Name == definition.Name) is { } variable:
                        notes.Add(CreateNote(line, variable is Variable<bool> ? "▸ check box in Settings" : "▸ slider in Settings", Palette.DimText));
                        break;
                    case DefinitionKind.Track when result?.Tracks.FirstOrDefault(x => x.Info.Name == definition.Name) is { } track:
                        notes.Add(new TextNote(line, CurveWidth, (context, area) => DrawCurve(context, area.Deflate(new Thickness(0, 2)), track, isOld), Math.Min(2, definition.LastLine - definition.Line + 1)));
                        break;
                    case DefinitionKind.Scene:
                        notes.Add(CreateSceneNote(line, definition.Name, video, isOld));
                        break;
                }
            }
            editor.Notes = notes;
        }

        private TextNote CreateSceneNote(int line, string name, VideoViewModel? video, bool isOld)
        {
            if (video is null) return CreateNote(line, "Analyze a video to see its scenes", Palette.DimText);
            var analyzed = main.Videos.Videos.Where(x => x.Analysis is not null).ToArray();
            int Count(VideoViewModel x) => vm.Get(x)?.Scenes.Count(y => y.Name == name) ?? 0;
            var all = analyzed.Sum(Count);
            static string GetText(int count) => count == 1 ? "1 scene" : $"{count} scenes";
            if (isOld) return CreateNote(line, vm.Valid is null ? "Not used because of the errors" : $"{GetText(all)}, from before the errors", Palette.DimText);
            var text = $"{GetText(Count(video))} in {video.Name}" + (analyzed.Length > 1 ? $", {all} in all videos" : "");
            // Also if all of them are too short
            return CreateNote(line, text, all == 0 || analyzed.All(x => vm.Get(x) is not { Shots.Count: > 0 }) ? Palette.Snap : Palette.GraphicAccent);
        }

        private static TextNote CreateNote(int line, string text, IBrush brush)
        {
            var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, brush);
            return new TextNote(line, Math.Ceiling(formatted.Width), (context, area) => context.DrawText(formatted, new Point(area.X, area.Center.Y - formatted.Height / 2)));
        }

        // The highest value of every pixel, so that no peak is lost
        private static void DrawCurve(DrawingContext context, Rect area, AnalysisTrack track, bool isOld)
        {
            context.FillRectangle(Palette.Background, area);
            if (track.Values.Count == 0 || area.Height < 4) return;
            var range = Math.Max(track.Maximum - track.Minimum, float.Epsilon);
            double GetY(float value) => area.Bottom - 1 - (value - track.Minimum) / range * (area.Height - 3);
            var columns = (int)area.Width;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(area.X, GetY(0)), true);
                for (int i = 0; i < columns; i++)
                {
                    var first = (int)((long)i * track.Values.Count / columns);
                    var last = Math.Max(first + 1, (int)((long)(i + 1) * track.Values.Count / columns));
                    float? highest = null;
                    for (int j = first; j < last; j++) if (track.Values[j] is float value && !(value <= highest)) highest = value;
                    g.LineTo(new Point(area.X + i, GetY(highest ?? 0)));
                }
                g.LineTo(new Point(area.Right, GetY(0)));
                g.EndFigure(true);
            }
            var brush = isOld ? Palette.DimText : Palette.GraphicAccent;
            using (context.PushOpacity(0.3)) context.DrawGeometry(brush, null, geometry);
            context.DrawGeometry(null, new Pen(brush), geometry);
        }

        #endregion
    }
}
