using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Threading;
using Skmr.Editor.MotionGraphics.UI.Obsidian;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.MotionGraphics.UI.Views.Obsidian;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Text;
using Skmr.Editor.UI.Components.Text.Markdown;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>The page on which the text of the video is written, next to it the formatted text.</summary>
    internal class ScriptControl : UserControl
    {
        private const double TextWidth = 720;

        private enum Mode { Write, Both, Read }

        private readonly ScriptViewModel vm;
        private readonly MarkdownView view = new(TextTheme.Prose, TextWidth);
        private readonly TextEditor editor = new(new MarkdownLanguage(), TextTheme.Prose)
        {
            MaximumTextWidth = TextWidth,
            Hint = "Write your script here. # begins the title, ## a section, **bold**, - lists",
        };
        private readonly TextBlock imported = new()
        {
            FontSize = 11,
            Foreground = Palette.DimText,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new(8, 0),
        };
        private Mode mode = Mode.Both;
        private bool isViewPending;
        private bool isReplacing;

        public ScriptControl(ScriptViewModel vm)
        {
            this.vm = vm;

            var editorPanel = new Border { Background = Palette.Track, Child = editor.View };
            var viewPanel = new Border { Background = Palette.Background, Child = view };
            var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new(8, 6), HorizontalAlignment = HorizontalAlignment.Right };
            var texts = new UniformGrid { Rows = 1, Children = { editorPanel, viewPanel } };

            void Open(Mode value)
            {
                mode = value;
                editorPanel.IsVisible = mode != Mode.Read;
                viewPanel.IsVisible = mode != Mode.Write;
                for (int i = 0; i < modes.Children.Count; i++) ((Button)modes.Children[i]).Background = i == (int)mode ? Palette.Selected : Palette.Item;
                UpdateView();
            }
            modes.With(
                Palette.CreateButton("Write", "Only the editor", () => Open(Mode.Write)),
                Palette.CreateButton("Both", "Editor and formatted text", () => Open(Mode.Both)),
                Palette.CreateButton("Read", "Only the formatted text", () => Open(Mode.Read)));

            var import = Palette.CreateButton("From Obsidian…", "Use a note and its pictures as script", Import);
            import.Background = Palette.Item;

            Background = Palette.Border;
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,1,*"),
                Children =
                {
                    new Grid
                    {
                        Background = Palette.Background,
                        ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"),
                        Children = { Palette.CreateTitle("Script").Col(0), import.Col(1), imported.Col(2), modes.Col(3) },
                    }.Row(0),
                    texts.Row(2),
                },
            };

            editor.Document.Changed += _ =>
            {
                if (!isReplacing) vm.Edit(editor.Document.Text);
                UpdateView();
            };
            editor.LostFocus += (_, _) => vm.Commit();
            vm.Replaced += () =>
            {
                isReplacing = true;
                editor.Document.Text = vm.Text;
                imported.Text = null;
                isReplacing = false;
            };
            Open(Mode.Both);
        }

        private async void Import()
        {
            if (TopLevel.GetTopLevel(this) is not Window window) return;
            if (await new NoteDialog().ShowDialog<SelectedNote?>(window) is not SelectedNote selected) return;

            try
            {
                var note = await Task.Run(() => ObsidianNote.Read(selected.Vault, selected.Note));
                if (!string.IsNullOrWhiteSpace(vm.Text) && vm.Text != note.Text
                    && await Dialogs.Show(window, "Script", $"Do you want to replace the current script with \"{selected.Note.Name}\"?", "Replace", "Cancel") != 0) return;

                vm.Import(note);
                imported.Text = $"{selected.Note.Name}: {note.Images.Count} pictures" + (note.Skipped.Count == 0 ? "" : $", not imported: {string.Join(", ", note.Skipped)}");
                ToolTip.SetTip(imported, note.Skipped.Count == 0 ? null : "These files were not found, are online or have an unknown format:\n" + string.Join("\n", note.Skipped));
                FocusEditor();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Dialogs.Show(window, "Script", e.Message, "OK");
            }
        }

        /// <summary>Writing can go on immediately.</summary>
        public void FocusEditor() => Dispatcher.UIThread.Post(() =>
        {
            if (editor.IsEffectivelyVisible) editor.Focus();
        }, DispatcherPriority.Loaded);

        // Several changes at once are only shown a single time
        private void UpdateView()
        {
            if (isViewPending || mode == Mode.Write) return;
            isViewPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                isViewPending = false;
                view.Show(editor.Document.Lines);
            }, DispatcherPriority.Background);
        }
    }
}
