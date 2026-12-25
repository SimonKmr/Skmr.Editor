using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Declarative;
using Avalonia.Threading;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.ViewModels;
using Skmr.Editor.UI.Components;
using System;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Views
{
    /// <summary>Chooses the composition that is edited: the video or one of the motion graphics.</summary>
    internal class CompositionBar : UserControl
    {
        private readonly CompositionsViewModel vm;
        private readonly ComboBox list = Palette.CreateComboBox();
        private readonly TextBox name = new() { FontSize = 11, MinHeight = 0, Height = 22, Padding = new(6, 2), IsVisible = false };
        private Composition? renamed;
        private bool isUpdating;

        public CompositionBar(DocumentViewModel document, CompositionsViewModel vm)
        {
            this.vm = vm;
            list.Width = double.NaN;
            list.HorizontalAlignment = HorizontalAlignment.Stretch;
            ToolTip.SetTip(list, "The composition that is edited");
            list.SelectionChanged += (_, _) =>
            {
                if (!isUpdating && vm.All.ElementAtOrDefault(list.SelectedIndex) is { } composition) vm.Open(composition);
            };
            // Otherwise the keys would still belong to the list instead of the timeline
            list.DropDownClosed += (_, _) => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

            var rename = CreateItem("Rename", StartRename);
            var delete = CreateItem("Delete", Delete);
            var menu = new MenuFlyout { Items = { rename, CreateItem("Duplicate", vm.Duplicate), delete } };
            var create = Palette.CreateButton("+", "New motion graphic", () =>
            {
                CompleteRename(true);
                vm.Create();
            });
            var more = Palette.CreateButton("…", "Rename, duplicate or delete", () => { });
            more.Flyout = menu;
            create.Background = more.Background = Palette.Item;

            name.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                CompleteRename(e.Key == Key.Enter);
                e.Handled = true;
            };
            name.LostFocus += (_, _) => CompleteRename(true);

            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                ColumnSpacing = 4,
                Margin = new(8, 8, 8, 0),
                Children = { list.Col(0), name.Col(0), create.Col(1), more.Col(2) },
            };

            void Update()
            {
                isUpdating = true;
                var names = vm.All.Select(x => x.Name).ToArray();
                if (list.ItemsSource is not string[] old || !old.SequenceEqual(names)) list.ItemsSource = names;
                list.SelectedIndex = vm.All.ToList().IndexOf(vm.Current);
                rename.IsEnabled = delete.IsEnabled = !vm.IsVideo;
                isUpdating = false;
            }
            document.Changed += change =>
            {
                if (change.HasFlag(Change.Structure)) Update();
            };
            document.CompositionOpened += () => CompleteRename(true);
            Update();
        }

        private static MenuItem CreateItem(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action();
            return item;
        }

        private async void Delete()
        {
            var composition = vm.Current;
            var count = vm.GetUses(composition).Count();
            if (count > 0 && await Dialogs.Show((Window)TopLevel.GetTopLevel(this)!, "Delete motion graphic",
                $"\"{composition.Name}\" is used {(count == 1 ? "once" : $"{count} times")}. It is deleted there as well.", "Delete", "Cancel") != 0) return;
            if (vm.Current == composition) vm.Delete();
        }

        private void StartRename()
        {
            renamed = vm.Current;
            name.Text = renamed.Name;
            name.IsVisible = true;
            list.IsVisible = false;
            // After the menu gave back the focus
            Dispatcher.UIThread.Post(() =>
            {
                name.Focus();
                name.SelectAll();
            }, DispatcherPriority.Loaded);
        }

        private void CompleteRename(bool isAccepted)
        {
            if (renamed is not Composition composition) return;
            renamed = null;
            name.IsVisible = false;
            list.IsVisible = true;
            if (isAccepted) vm.Rename(composition, name.Text ?? "");
        }
    }
}
