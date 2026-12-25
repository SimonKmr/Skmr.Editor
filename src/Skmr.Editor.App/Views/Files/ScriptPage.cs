using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Media;
using Avalonia.Threading;
using Skmr.Editor.App.Files;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Views.Files;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Text.Markdown;
using Skmr.Editor.UI.Components.Text;
using Skmr.Editor.UI.Components;
using System.IO;
using System.Linq;

namespace Skmr.Editor.App.Views.Files
{
    /// <summary>The blocks of the opened script, and everything about the selected one to the right</summary>
    internal class ScriptPage : UserControl, IFilePage
    {
        private readonly MainViewModel vm;
        private readonly TextEditor editor = new(new MarkdownLanguage(), TextTheme.Prose)
        {
            MaximumTextWidth = 720,
            Hint = "Write here, or choose a script to the left. # begins the title, ## a section",
        };
        private readonly IItemPanel[] panels;
        private readonly ScrollViewer side = new() { Background = Palette.Background, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        private bool isReplacing;

        public FileKind Kind => FileKind.Script;
        Control IFilePage.Content => this;

        public ScriptPage(MainViewModel vm)
        {
            this.vm = vm;
            var blocks = vm.Blocks;
            panels = [new GraphicPanel(vm), new PassagePanel(), new FilePanel(vm), new MissingPanel()];

            var title = Palette.CreateTitle("");
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var list = new BlockList(blocks);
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
            Palette.SetAccent(use);
            edit.Background = Palette.Item;

            Background = Palette.Border;
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,1,360"),
                Children =
                {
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
                                Children = { title.Col(0), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 }.With(edit, use, DetailsView.CreateButton(vm.Details)).Col(1) },
                            }.Row(0),
                            new Panel { Children = { list, hint, text } }.Row(1),
                        },
                    }.Col(0),
                    new Grid
                    {
                        RowDefinitions = new RowDefinitions("*,Auto"),
                        Children = { side.Row(0), new DetailsView(vm.Details, isBelow: true).Row(1) },
                    }.Col(2),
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
                blocks.Refresh();
            }
            void Update()
            {
                var isPreview = blocks.Preview is not null;
                title.Text = blocks.Error ?? (isPreview ? Path.GetFileNameWithoutExtension(blocks.Preview!.Name) : "Script of the project");
                title.Foreground = blocks.Error is null ? Palette.Text : Palette.Error;
                use.IsVisible = isPreview && blocks.Error is null;
                edit.IsVisible = !isPreview;
                hint.IsVisible = blocks.Items.Count == 0 && !isPreview;
            }
            blocks.ItemsChanged += Update;
            blocks.SelectionChanged += UpdateSide;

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
            bool IsVisiblePage() => vm.IsVisible(PanelIds.File) && vm.Files.Opened?.Kind == Kind;
            vm.Files.OpenedChanged += () =>
            {
                if (text.IsVisible) ShowEditor(false);
            };
            vm.Document.Changed += change =>
            {
                if (change.HasFlag(Change.Structure) && IsVisiblePage()) blocks.Refresh();
            };
            var wasVisible = false;
            vm.PanelsChanged += () =>
            {
                var isVisible = IsVisiblePage();
                if (isVisible && !wasVisible) blocks.Refresh();
                wasVisible = isVisible;
            };
            Update();
            UpdateSide();
        }

        private async void Use()
        {
            var project = vm.Document.Project;
            if (!string.IsNullOrWhiteSpace(project.Script) && TopLevel.GetTopLevel(this) is Window window
                && await Dialogs.Show(window, "Script", "Do you want to replace the current script of the project? Your choices of templates stay.", "Replace", "Cancel") != 0) return;
            vm.Blocks.UsePreview();
        }

        #region Side

        private void UpdateSide()
        {
            var item = vm.Blocks.Selected;
            side.Content = item is null ? CreateOverview() : panels.Select(x => x.Create(item)).FirstOrDefault(x => x is not null);
        }

        /// <summary>What is in the script, and what is made from each kind of block</summary>
        private StackPanel CreateOverview()
        {
            var blocks = vm.Blocks;
            var items = blocks.Items;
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
                var list = PanelParts.CreateTemplateList(vm.Document.Project, null, blocks.GetBlockTemplate(block), x => blocks.SetBlockTemplate(block, x ?? ""));
                templates.Children.Add(PanelParts.CreateRow(block == BlockKinds.Picture ? "Picture" : block, list));
            }
            return new StackPanel { Children = { found, templates } };
        }

        #endregion
    }
}
