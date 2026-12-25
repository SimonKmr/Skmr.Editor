using Avalonia.Controls;
using Avalonia.Input;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.UI.Components.Timeline;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Views.Timeline.Composition
{
    /// <summary>Shows the layers and keyframes of the composition, positions are frames.</summary>
    internal class CompositionTimeline : ITimeline
    {
        private readonly MainViewModel vm;
        private readonly RowOrder order;
        private ITimelineRow[] rows;

        public int Length => vm.Document.Project.Length;
        public int PositionsPerSecond => vm.Document.Project.Fps;
        public int Position => vm.Playback.CurrentFrame;
        public IReadOnlyList<ITimelineRow> Rows => rows;
        public IEnumerable<int> SnapPositions => vm.Timeline.GetSnapFrames([], includePlayhead: false);
        public Control Overlay => order;

        public event Action<TimelineChange>? Changed;

        public CompositionTimeline(MainViewModel vm)
        {
            this.vm = vm;
            order = new RowOrder(() => rows!, x => x is LayerRow, x => x is KeyframeRow, (index, target) => vm.Layers.MoveTo(vm.Document.Project.Layers[index], target));
            rows = CreateRows();
            vm.Document.Changed += OnChanged;
        }

        // The clips of the video have their own timeline
        private ITimelineRow[] CreateRows() => vm.Compositions.IsVideo ? [] : vm.Timeline.GetRows()
            .Select(x => x.Property is null ? (ITimelineRow)new LayerRow(vm, order, x.Layer) : new KeyframeRow(vm, x.Layer, x.Property))
            .ToArray();

        private void OnChanged(Change change)
        {
            var result = (TimelineChange)0;
            if (change.HasFlag(Change.Frame)) result |= TimelineChange.Position;
            if ((change & (Change.Values | Change.Selection)) != 0) result |= TimelineChange.Content;
            if (change.HasFlag(Change.Structure))
            {
                rows = CreateRows();
                result |= TimelineChange.Rows;
            }
            Changed?.Invoke(result);
        }

        public void GoTo(int position) => vm.Playback.GoTo(position);

        public string Format(int position)
        {
            var seconds = position / PositionsPerSecond;
            return $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}:{position % PositionsPerSecond:00}   {position}";
        }

        public string FormatPart(int position) => $"{position}f";

        public ITimelineDrag Press(TimelinePointer pointer) => new SelectionDrag(vm, this, pointer);

        public ContextMenu CreateMenu(TimelinePointer pointer) => CreateMenu(vm);

        /// <summary>Everything that can be done with the selected keyframes</summary>
        public static ContextMenu CreateMenu(MainViewModel vm)
        {
            var menu = new ContextMenu();
            void Add(string text, string? gesture, bool isEnabled, Action action)
            {
                var item = CreateItem(text, isEnabled, action);
                if (gesture is not null) item.InputGesture = KeyGesture.Parse(gesture);
                menu.Items.Add(item);
            }

            var hasSelection = vm.Keyframes.Selected.Count > 0;
            Add("Linear", null, hasSelection, () => vm.Keyframes.SetEasing(Easing.Linear));
            Add("Easy ease", "F9", hasSelection, () => vm.Keyframes.SetEasing(Easing.EaseInOut));
            Add("Ease in", null, hasSelection, () => vm.Keyframes.SetEasing(Easing.EaseIn));
            Add("Ease out", null, hasSelection, () => vm.Keyframes.SetEasing(Easing.EaseOut));
            Add("Overshoot", null, hasSelection, () => vm.Keyframes.SetEasing(Easing.Overshoot));
            Add("Hold", null, hasSelection, () => vm.Keyframes.SetEasing(Easing.Hold));
            menu.Items.Add(new Separator());
            Add("Copy", "Ctrl+C", hasSelection, vm.Keyframes.Copy);
            Add("Paste at playhead", "Ctrl+V", true, vm.Keyframes.Paste);
            Add("Delete", "Delete", hasSelection, vm.Keyframes.Delete);
            return menu;
        }

        public static MenuItem CreateItem(string text, bool isEnabled, Action action)
        {
            var item = new MenuItem { Header = text, IsEnabled = isEnabled };
            item.Click += (_, _) => action();
            return item;
        }
    }
}
