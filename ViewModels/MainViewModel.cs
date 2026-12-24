using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    [Flags]
    public enum Change
    {
        /// <summary>The playhead moved</summary>
        Frame = 1,
        /// <summary>Values, keyframes or times changed</summary>
        Values = 2,
        /// <summary>Layers or properties were added, removed, renamed or reordered</summary>
        Structure = 4,
        Selection = 8,
        All = Frame | Values | Structure | Selection,
    }

    /// <param name="Property">null for the row of the layer itself</param>
    public record TimelineRow(Layer Layer, AnimatedProperty? Property);

    /// <summary>
    /// The opened project and everything that can be done with it. Edits are shown immediately, but only
    /// become a step for undo with <see cref="Commit"/>, so that dragging something is a single step.
    /// </summary>
    public class MainViewModel
    {
        private const int MaximumUndoSteps = 200;

        private readonly List<string> undoSteps = [];
        private readonly Stack<string> redoSteps = [];
        private string committed;
        private string saved;

        private readonly HashSet<KeyframeModel> selectedKeyframes = [];
        private List<(string Layer, string Property, ValueKind Kind, KeyframeModel Keyframe)> copiedKeyframes = [];

        public Project Project { get; private set; } = new();
        public string? FilePath { get; private set; }
        public int CurrentFrame { get; private set; }
        public Layer? SelectedLayer { get; private set; }
        public IReadOnlyCollection<KeyframeModel> SelectedKeyframes => selectedKeyframes;

        public bool CanUndo => undoSteps.Count > 0;
        public bool CanRedo => redoSteps.Count > 0;
        public bool HasUnsavedChanges => committed != saved;

        public event Action<Change>? Changed;

        public MainViewModel()
        {
            committed = saved = Project.Save();
        }

        public void Notify(Change change) => Changed?.Invoke(change);

        #region Project

        public void New() => Open(new Project(), null);

        public void Open(Project project, string? path)
        {
            Project = project;
            FilePath = path;
            committed = saved = project.Save();
            undoSteps.Clear();
            redoSteps.Clear();
            selectedKeyframes.Clear();
            SelectedLayer = project.Layers.FirstOrDefault();
            CurrentFrame = 0;
            Notify(Change.All);
        }

        public void MarkAsSaved(string path)
        {
            FilePath = path;
            saved = committed;
            Notify(Change.Structure);
        }

        public void SetFormat(int width, int height, int fps, int length)
        {
            var oldLength = Project.Length;
            Project.Width = Math.Clamp(width, 1, Project.MaximumSize);
            Project.Height = Math.Clamp(height, 1, Project.MaximumSize);
            Project.Fps = Math.Clamp(fps, 1, 1000);
            Project.Length = Math.Clamp(length, 1, Project.MaximumLength);

            // Layers that were visible until the end stay so
            foreach (var layer in Project.Layers.Where(x => x.End == oldLength && x.Start < Project.Length)) layer.End = Project.Length;

            CurrentFrame = Math.Min(CurrentFrame, Project.Length - 1);
            Commit();
            Notify(Change.All);
        }

        #endregion

        #region Undo

        /// <summary>Completes an edit, nothing happens when there was no change.</summary>
        public void Commit()
        {
            var current = Project.Save();
            if (current == committed) return;

            undoSteps.Add(committed);
            if (undoSteps.Count > MaximumUndoSteps) undoSteps.RemoveAt(0);
            redoSteps.Clear();
            committed = current;
        }

        public void Undo()
        {
            Commit();
            if (!CanUndo) return;

            redoSteps.Push(committed);
            committed = undoSteps[^1];
            undoSteps.RemoveAt(undoSteps.Count - 1);
            Restore();
        }

        public void Redo()
        {
            Commit();
            if (!CanRedo) return;

            undoSteps.Add(committed);
            committed = redoSteps.Pop();
            Restore();
        }

        private void Restore()
        {
            var old = Project.Layers;
            var selected = SelectedLayer is null ? -1 : old.IndexOf(SelectedLayer);

            Project = Project.Load(committed);
            if (old.Count == Project.Layers.Count)
            {
                for (int i = 0; i < old.Count; i++) Project.Layers[i].IsExpanded = old[i].IsExpanded;
            }

            SelectedLayer = Project.Layers.ElementAtOrDefault(Math.Min(selected, Project.Layers.Count - 1));
            selectedKeyframes.Clear();
            CurrentFrame = Math.Min(CurrentFrame, Project.Length - 1);
            Notify(Change.All);
        }

        #endregion

        #region Layers

        public Layer AddLayer(string type)
        {
            var layer = Project.CreateLayer(type);
            InsertLayer(layer, SelectedLayer is null ? 0 : Project.Layers.IndexOf(SelectedLayer));
            return layer;
        }

        public void DuplicateLayer()
        {
            if (SelectedLayer is null) return;
            InsertLayer(Project.LoadLayer(Project.SaveLayer(SelectedLayer)), Project.Layers.IndexOf(SelectedLayer));
        }

        private void InsertLayer(Layer layer, int index)
        {
            layer.Name = GetFreeName(layer.Name);
            Project.Layers.Insert(Math.Max(0, index), layer);
            SelectedLayer = layer;
            selectedKeyframes.Clear();
            Commit();
            Notify(Change.Values | Change.Structure | Change.Selection);
        }

        private string GetFreeName(string name)
        {
            var parts = name.Split(' ');
            if (parts.Length > 1 && int.TryParse(parts[^1], out _)) name = string.Join(' ', parts[..^1]);

            var result = name;
            for (int i = 2; Project.Layers.Any(x => x.Name == result); i++) result = $"{name} {i}";
            return result;
        }

        public void DeleteLayer()
        {
            if (SelectedLayer is null) return;

            var index = Project.Layers.IndexOf(SelectedLayer);
            Project.Layers.RemoveAt(index);
            SelectedLayer = Project.Layers.ElementAtOrDefault(Math.Min(index, Project.Layers.Count - 1));
            selectedKeyframes.Clear();
            Commit();
            Notify(Change.Values | Change.Structure | Change.Selection);
        }

        /// <param name="offset">Negative to move the layer to the front</param>
        public void MoveLayer(int offset)
        {
            if (SelectedLayer is null) return;

            var index = Project.Layers.IndexOf(SelectedLayer);
            var target = Math.Clamp(index + offset, 0, Project.Layers.Count - 1);
            if (target == index) return;

            Project.Layers.RemoveAt(index);
            Project.Layers.Insert(target, SelectedLayer);
            Commit();
            Notify(Change.Values | Change.Structure);
        }

        public void SelectLayer(Layer? layer)
        {
            if (layer == SelectedLayer) return;
            SelectedLayer = layer;
            Notify(Change.Selection);
        }

        public void ToggleVisibility(Layer layer)
        {
            layer.IsVisible = !layer.IsVisible;
            Commit();
            Notify(Change.Values);
        }

        public void ToggleExpanded(Layer layer)
        {
            layer.IsExpanded = !layer.IsExpanded;
            Notify(Change.Structure);
        }

        public void RenameLayer(Layer layer, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || layer.Name == name) return;
            layer.Name = name.Trim();
            Commit();
            Notify(Change.Structure);
        }

        #endregion

        #region Playhead

        public void GoTo(int frame)
        {
            frame = Math.Clamp(frame, 0, Project.Length - 1);
            if (frame == CurrentFrame) return;
            CurrentFrame = frame;
            Notify(Change.Frame);
        }

        /// <summary>Jumps to the next keyframe or the start or end of a layer that is shown in the timeline.</summary>
        public void GoToNextPoint(bool forward)
        {
            var frames = GetSnapFrames([], includePlayhead: false);
            var target = forward
                ? frames.Where(x => x > CurrentFrame).DefaultIfEmpty(CurrentFrame).Min()
                : frames.Where(x => x < CurrentFrame).DefaultIfEmpty(CurrentFrame).Max();
            GoTo(target);
        }

        public void GoToNextKeyframe(AnimatedProperty property, bool forward)
        {
            var keyframe = forward
                ? property.Keyframes.FirstOrDefault(x => x.Frame > CurrentFrame)
                : property.Keyframes.LastOrDefault(x => x.Frame < CurrentFrame);
            if (keyframe is not null) GoTo(keyframe.Frame);
        }

        #endregion

        #region Timeline

        public IEnumerable<TimelineRow> GetRows()
        {
            foreach (var layer in Project.Layers)
            {
                yield return new TimelineRow(layer, null);
                if (!layer.IsExpanded) continue;
                foreach (var property in layer.AnimatedProperties) yield return new TimelineRow(layer, property);
            }
        }

        /// <summary>Frames that things can snap to while they are moved</summary>
        public IEnumerable<int> GetSnapFrames(IReadOnlyCollection<KeyframeModel> ignored, bool includePlayhead = true, Layer? ignoredLayer = null)
        {
            var frames = GetRows()
                .Where(x => x.Property is not null)
                .SelectMany(x => x.Property!.Keyframes)
                .Where(x => !ignored.Contains(x))
                .Select(x => x.Frame)
                .Concat(Project.Layers.Where(x => x != ignoredLayer).SelectMany(x => new[] { x.Start, x.End }))
                .Append(0)
                .Append(Project.Length - 1);
            return includePlayhead ? frames.Append(CurrentFrame) : frames;
        }

        public void SelectKeyframes(IEnumerable<KeyframeModel> keyframes, bool add = false)
        {
            if (!add) selectedKeyframes.Clear();
            selectedKeyframes.UnionWith(keyframes);
            Notify(Change.Selection);
        }

        public void ToggleKeyframeSelection(KeyframeModel keyframe)
        {
            if (!selectedKeyframes.Remove(keyframe)) selectedKeyframes.Add(keyframe);
            Notify(Change.Selection);
        }

        public void SelectAllKeyframes()
            => SelectKeyframes(GetRows().Where(x => x.Property is not null).SelectMany(x => x.Property!.Keyframes));

        /// <summary>Turns the animation on with a first keyframe, or off with the current value.</summary>
        public void ToggleAnimation(AnimatedProperty property)
        {
            if (property.IsAnimated) property.RemoveAnimation(CurrentFrame);
            else property.SetKeyframe(CurrentFrame, property.Value);
            CompleteKeyframeEdit();
        }

        /// <summary>Adds a keyframe with the current value, or removes the existing one.</summary>
        public void ToggleKeyframe(AnimatedProperty property, int frame)
        {
            if (property.GetKeyframe(frame) is KeyframeModel keyframe) property.RemoveKeyframes(x => x == keyframe);
            else property.SetKeyframe(frame, property.GetValue(frame));
            CompleteKeyframeEdit();
        }

        public void SetValue(AnimatedProperty property, double[] value)
        {
            property.SetValue(CurrentFrame, value);
            Notify(Change.Values);
        }

        public void SetEasing(Easing easing)
        {
            foreach (var keyframe in selectedKeyframes) keyframe.Easing = easing;
            foreach (var property in GetSelectedProperties()) property.Update();
            CompleteKeyframeEdit();
        }

        public void DeleteKeyframes()
        {
            foreach (var property in GetSelectedProperties()) property.RemoveKeyframes(selectedKeyframes.Contains);
            CompleteKeyframeEdit();
        }

        /// <param name="original">The frames before the keyframes were moved</param>
        public void MoveKeyframes(IReadOnlyDictionary<KeyframeModel, int> original, int offset)
        {
            if (original.Count == 0) return;

            // All keep their distance, also at the borders
            offset = Math.Clamp(offset, -original.Values.Min(), Math.Max(0, Project.Length - 1 - original.Values.Max()));
            foreach (var (keyframe, frame) in original) keyframe.Frame = frame + offset;
            foreach (var property in GetSelectedProperties()) property.Update();
            Notify(Change.Values);
        }

        /// <summary>Moved keyframes replace the ones that were at the same place.</summary>
        public void CompleteMove()
        {
            foreach (var property in GetSelectedProperties())
            {
                var frames = property.Keyframes.Where(selectedKeyframes.Contains).Select(x => x.Frame).ToHashSet();
                property.RemoveKeyframes(x => !selectedKeyframes.Contains(x) && frames.Contains(x.Frame));
            }
            CompleteKeyframeEdit();
        }

        public void NudgeKeyframes(int offset)
        {
            MoveKeyframes(selectedKeyframes.ToDictionary(x => x, x => x.Frame), offset);
            CompleteMove();
        }

        /// <summary>Moves the layer together with its keyframes.</summary>
        public void MoveLayerTime(Layer layer, int offset)
        {
            // At least one frame remains in the composition
            offset = Math.Clamp(offset, 1 - layer.End, Project.Length - 1 - layer.Start);

            // Keyframes can not be before the first frame
            var first = layer.AnimatedProperties.SelectMany(x => x.Keyframes).Select(x => x.Frame).DefaultIfEmpty(int.MaxValue).Min();
            if (offset < 0 && first != int.MaxValue) offset = Math.Max(offset, -first);

            layer.Start += offset;
            layer.End += offset;
            foreach (var property in layer.AnimatedProperties)
            {
                foreach (var keyframe in property.Keyframes) keyframe.Frame += offset;
                property.Update();
            }
            Notify(Change.Values);
        }

        public void TrimLayer(Layer layer, int? start = null, int? end = null)
        {
            if (start is int s) layer.Start = Math.Clamp(s, Math.Min(0, layer.Start), layer.End - 1);
            if (end is int e) layer.End = Math.Clamp(e, layer.Start + 1, Math.Max(Project.Length, layer.End));
            Notify(Change.Values);
        }

        public void CopyKeyframes()
        {
            if (selectedKeyframes.Count == 0) return;
            copiedKeyframes = (
                from layer in Project.Layers
                from property in layer.AnimatedProperties
                from keyframe in property.Keyframes
                where selectedKeyframes.Contains(keyframe)
                select (layer.Name, property.Name, property.Kind, keyframe.Clone())).ToList();
        }

        /// <summary>
        /// The first copied keyframe is placed at the playhead. Keyframes of a single layer go to the
        /// selected layer, others back to the layers that they come from.
        /// </summary>
        public void PasteKeyframes()
        {
            if (copiedKeyframes.Count == 0) return;

            var isSingleLayer = copiedKeyframes.All(x => x.Layer == copiedKeyframes[0].Layer);
            var offset = CurrentFrame - copiedKeyframes.Min(x => x.Keyframe.Frame);
            var pasted = new List<KeyframeModel>();

            foreach (var (layerName, propertyName, kind, keyframe) in copiedKeyframes)
            {
                var layer = isSingleLayer && SelectedLayer is not null ? SelectedLayer : Project.Layers.FirstOrDefault(x => x.Name == layerName);
                var property = layer?.AnimatedProperties.FirstOrDefault(x => x.Name == propertyName && x.Kind == kind);
                var frame = keyframe.Frame + offset;
                if (property is null || frame >= Project.Length) continue;
                pasted.Add(property.SetKeyframe(frame, keyframe.Value, keyframe.Easing));
            }

            selectedKeyframes.Clear();
            selectedKeyframes.UnionWith(pasted);
            CompleteKeyframeEdit();
        }

        private AnimatedProperty[] GetSelectedProperties() => Project.Layers
            .SelectMany(x => x.AnimatedProperties)
            .Where(x => x.Keyframes.Any(selectedKeyframes.Contains))
            .ToArray();

        private void CompleteKeyframeEdit()
        {
            // Forget keyframes that do not exist anymore
            selectedKeyframes.IntersectWith(Project.Layers.SelectMany(x => x.AnimatedProperties).SelectMany(x => x.Keyframes));
            Commit();
            Notify(Change.Values | Change.Selection);
        }

        #endregion
    }
}
