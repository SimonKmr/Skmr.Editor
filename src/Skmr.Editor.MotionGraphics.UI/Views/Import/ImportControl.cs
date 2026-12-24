using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Threading;
using Skmr.Editor.MotionGraphics.UI.Import;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Text;
using Skmr.Editor.UI.Components.Text.Markdown;
using System.IO;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views.Import
{
    /// <summary>Files to the left, the blocks of the script in the middle, and everything about the selected one to the right</summary>
    internal class ImportControl : UserControl
    {
        private readonly MainViewModel vm;
        private readonly TextEditor editor = new(new MarkdownLanguage(), TextTheme.Prose)
        {
            MaximumTextWidth = 720,
            Hint = "Write here, or open a folder and choose a script. # begins the title, ## a section",
        };
        private readonly IItemPanel[] panels;
        private readonly ScrollViewer side = new() { Background = Palette.Background, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        private bool isReplacing;

        public ImportControl(MainViewModel vm)
        {
            this.vm = vm;
            var import = vm.Import;
            panels = [new GraphicPanel(vm), new PassagePanel(), new VideoPanel(vm), new AudioPanel(), new MissingPanel()];

            var title = Palette.CreateTitle("");
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var blocks = new BlockList(import);
            var text = new Border { Background = Palette.Track, Child = editor.View, IsVisible = false };
            var hint = new TextBlock
            {
                Text = "Choose a script to the left, or write one with \"Edit text\".",
                FontSize = 12,
                Foreground = Palette.DimText,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new(0, 60),
                IsHitTestVisible = false,
            };

            var edit = Palette.CreateButton("Edit text", "Small changes, the file in the folder stays as it is", () => { });
            edit.Click += (_, _) => ShowEditor(!text.IsVisible);
            var use = Palette.CreateButton("Use this script", "Makes it the script of the project", Use);
            var close = Palette.CreateButton("Back to the project", "Shows the script of the project again", import.ClosePreview);
            use.Background = Palette.Accent;
            use.Foreground = Palette.Track;
            edit.Background = close.Background = Palette.Item;

            Background = Palette.Border;
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("300,1,*,1,360"),
                Children =
                {
                    new FileTree(import).Col(0),
                    new Grid
                    {
                        RowDefinitions = new RowDefinitions("Auto,*"),
                        Background = Palette.Background,
                        Children =
                        {
                            new Grid
                            {
                                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                                Margin = new(12, 6),
                                Children = { title.Col(0), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 }.With(edit, close, use).Col(1) },
                            }.Row(0),
                            new Panel { Children = { blocks, hint, text } }.Row(1),
                        },
                    }.Col(2),
                    side.Col(4),
                },
            };

            void ShowEditor(bool isVisible)
            {
                // The blocks are analyzed when the edit is complete
                if (text.IsVisible && !isVisible) vm.Script.Commit();
                text.IsVisible = isVisible;
                edit.Content = isVisible ? "Done" : "Edit text";
                // Only visible controls can have the focus, and it is arranged later
                if (isVisible) Dispatcher.UIThread.Post(() => editor.Focus(), DispatcherPriority.Loaded);
                import.Refresh();
            }
            void Update()
            {
                var isPreview = import.Preview is not null;
                if (isPreview && text.IsVisible)
                {
                    text.IsVisible = false;
                    edit.Content = "Edit text";
                }
                title.Text = import.Error ?? (isPreview ? Path.GetFileNameWithoutExtension(import.Preview!.Name) : "Script of the project");
                title.Foreground = import.Error is null ? Palette.Text : Palette.Error;
                use.IsVisible = close.IsVisible = isPreview;
                edit.IsVisible = !isPreview;
                hint.IsVisible = import.Items.Count == 0 && !isPreview;
            }
            import.ItemsChanged += Update;
            import.SelectionChanged += UpdateSide;

            editor.Document.Changed += _ =>
            {
                if (!isReplacing) vm.Script.Edit(editor.Document.Text);
            };
            editor.LostFocus += (_, _) => vm.Script.Commit();
            vm.Script.Replaced += () =>
            {
                isReplacing = true;
                editor.Document.Text = vm.Script.Text;
                isReplacing = false;
            };

            // The other areas change the project very often, for example while something is dragged
            vm.Document.Changed += change =>
            {
                if (change.HasFlag(Change.Structure) && vm.OpenArea == Area.Import) import.Refresh();
            };
            vm.OpenAreaChanged += () =>
            {
                if (vm.OpenArea == Area.Import) import.Refresh();
            };
            Update();
            UpdateSide();
        }

        private async void Use()
        {
            var project = vm.Document.Project;
            if (!string.IsNullOrWhiteSpace(project.Script) && TopLevel.GetTopLevel(this) is Window window
                && await Dialogs.Show(window, "Import", "Do you want to replace the current script of the project? Your choices of templates stay.", "Replace", "Cancel") != 0) return;
            vm.Import.UsePreview();
        }

        #region Side

        private void UpdateSide()
        {
            var item = vm.Import.Selected;
            side.Content = item is null ? CreateOverview() : panels.Select(x => x.Create(item)).FirstOrDefault(x => x is not null);
        }

        /// <summary>What is in the script, and what is made from each kind of block</summary>
        private StackPanel CreateOverview()
        {
            var import = vm.Import;
            var items = import.Items;
            var found = PanelParts.CreatePanel("Found in this script");
            void Add(int count, string one, string many)
            {
                if (count > 0) found.Children.Add(PanelParts.CreateText($"{count} {(count == 1 ? one : many)}"));
            }
            Add(items.OfType<HeadingItem>().Count(), "heading", "headings");
            Add(items.OfType<PassageItem>().Count(), "passage", "passages");
            Add(items.OfType<PictureItem>().Count(), "picture", "pictures");
            Add(items.OfType<FileItem>().Count(), "other file", "other files");
            Add(items.OfType<MissingItem>().Count(), "missing file", "missing files");
            if (items.Count == 0) found.Children.Add(PanelParts.CreateText("Nothing yet", isDim: true));

            var templates = PanelParts.CreatePanel("What the blocks become");
            foreach (var block in BlockKinds.All)
            {
                var list = PanelParts.CreateTemplateList(vm.Document.Project, null, import.GetBlockTemplate(block), x => import.SetBlockTemplate(block, x ?? ""));
                templates.Children.Add(PanelParts.CreateRow(block == BlockKinds.Picture ? "Picture" : block, list));
            }
            return new StackPanel { Children = { found, templates } };
        }

        #endregion
    }
}
