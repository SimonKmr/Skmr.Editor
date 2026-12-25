using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>The selected keyframes and everything that changes the animation of properties</summary>
    public class KeyframesViewModel
    {
        private readonly DocumentViewModel document;
        private readonly PlaybackViewModel playback;
        private readonly LayersViewModel layers;
        private readonly TimelineViewModel timeline;

        private readonly HashSet<KeyframeModel> selected = [];
        private List<(string Layer, string Property, ValueKind Kind, KeyframeModel Keyframe)> copied = [];

        public IReadOnlyCollection<KeyframeModel> Selected => selected;

        public KeyframesViewModel(DocumentViewModel document, PlaybackViewModel playback, LayersViewModel layers, TimelineViewModel timeline)
        {
            this.document = document;
            this.playback = playback;
            this.layers = layers;
            this.timeline = timeline;

            document.CompositionOpened += selected.Clear;
            document.LayersReplaced += (_, _) => selected.Clear();
            document.Restored += _ => selected.Clear();
            layers.ListChanged += selected.Clear;
        }

        public void GoToNext(AnimatedProperty property, bool forward)
        {
            var keyframe = forward
                ? property.Keyframes.FirstOrDefault(x => x.Frame > playback.CurrentFrame)
                : property.Keyframes.LastOrDefault(x => x.Frame < playback.CurrentFrame);
            if (keyframe is not null) playback.GoTo(keyframe.Frame);
        }

        public void Select(IEnumerable<KeyframeModel> keyframes, bool add = false)
        {
            if (!add) selected.Clear();
            selected.UnionWith(keyframes);
            document.Notify(Change.Selection);
        }

        public void ToggleSelection(KeyframeModel keyframe)
        {
            if (!selected.Remove(keyframe)) selected.Add(keyframe);
            document.Notify(Change.Selection);
        }

        public void SelectAll()
            => Select(timeline.GetRows().Where(x => x.Property is not null).SelectMany(x => x.Property!.Keyframes));

        /// <summary>Turns the animation on with a first keyframe, or off with the current value.</summary>
        public void ToggleAnimation(AnimatedProperty property)
        {
            if (property.IsAnimated) property.RemoveAnimation(playback.CurrentFrame);
            else property.SetKeyframe(playback.CurrentFrame, property.Value);
            CompleteEdit();
        }

        /// <summary>Adds a keyframe with the current value, or removes the existing one.</summary>
        public void Toggle(AnimatedProperty property, int frame)
        {
            if (property.GetKeyframe(frame) is KeyframeModel keyframe) property.RemoveKeyframes(x => x == keyframe);
            else property.SetKeyframe(frame, property.GetValue(frame));
            CompleteEdit();
        }

        public void SetValue(AnimatedProperty property, double[] value)
        {
            property.SetValue(playback.CurrentFrame, value);
            document.Notify(Change.Values);
        }

        /// <returns>The different curves after the selected keyframes, empty if none of them is followed by another one</returns>
        public IReadOnlyList<Easing> GetEasings() => [.. document.Project.Layers.SelectMany(x => x.AnimatedProperties)
            .SelectMany(x => x.Keyframes.SkipLast(1)).Where(selected.Contains).Select(x => x.Easing).Distinct()];

        public void SetEasing(Easing easing)
        {
            ChangeEasing(easing);
            CompleteEdit();
        }

        /// <summary><see cref="CompleteEasing"/> has to follow.</summary>
        public void ChangeEasing(Easing easing)
        {
            foreach (var keyframe in selected) keyframe.Easing = easing;
            foreach (var property in GetSelectedProperties()) property.Update();
            document.Notify(Change.Values);
        }

        public void CompleteEasing() => CompleteEdit();

        public void Delete()
        {
            foreach (var property in GetSelectedProperties()) property.RemoveKeyframes(selected.Contains);
            CompleteEdit();
        }

        /// <param name="original">The frames before the keyframes were moved</param>
        public void Move(IReadOnlyDictionary<KeyframeModel, int> original, int offset)
        {
            if (original.Count == 0) return;

            // Clips can have keyframes before the first frame. All keep their distance, also at the borders
            offset = Math.Clamp(offset, Math.Min(0, -original.Values.Min()), Math.Max(0, document.Project.Length - 1 - original.Values.Max()));
            foreach (var (keyframe, frame) in original) keyframe.Frame = frame + offset;
            foreach (var property in GetSelectedProperties()) property.Update();
            document.Notify(Change.Values);
        }

        /// <summary>Moved keyframes replace the ones that were at the same place.</summary>
        public void CompleteMove()
        {
            foreach (var property in GetSelectedProperties())
            {
                var frames = property.Keyframes.Where(selected.Contains).Select(x => x.Frame).ToHashSet();
                property.RemoveKeyframes(x => !selected.Contains(x) && frames.Contains(x.Frame));
            }
            CompleteEdit();
        }

        public void Nudge(int offset)
        {
            Move(selected.ToDictionary(x => x, x => x.Frame), offset);
            CompleteMove();
        }

        public void Copy()
        {
            if (selected.Count == 0) return;
            copied = (
                from layer in document.Project.Layers
                from property in layer.AnimatedProperties
                from keyframe in property.Keyframes
                where selected.Contains(keyframe)
                select (layer.Name, property.Name, property.Kind, keyframe.Clone())).ToList();
        }

        /// <summary>
        /// The first copied keyframe is placed at the playhead. Keyframes of a single layer go to the
        /// selected layer, others back to the layers that they come from.
        /// </summary>
        public void Paste()
        {
            if (copied.Count == 0) return;

            var isSingleLayer = copied.All(x => x.Layer == copied[0].Layer);
            var offset = playback.CurrentFrame - copied.Min(x => x.Keyframe.Frame);
            var pasted = new List<KeyframeModel>();

            foreach (var (layerName, propertyName, kind, keyframe) in copied)
            {
                var layer = isSingleLayer && layers.Selected is not null ? layers.Selected : document.Project.Layers.FirstOrDefault(x => x.Name == layerName);
                var property = layer?.AnimatedProperties.FirstOrDefault(x => x.Name == propertyName && x.Kind == kind);
                var frame = keyframe.Frame + offset;
                if (property is null || frame >= document.Project.Length) continue;
                pasted.Add(property.SetKeyframe(frame, keyframe.Value, keyframe.Easing));
            }

            selected.Clear();
            selected.UnionWith(pasted);
            CompleteEdit();
        }

        private AnimatedProperty[] GetSelectedProperties() => document.Project.Layers
            .SelectMany(x => x.AnimatedProperties)
            .Where(x => x.Keyframes.Any(selected.Contains))
            .ToArray();

        private void CompleteEdit()
        {
            // Forget keyframes that do not exist anymore
            selected.IntersectWith(document.Project.Layers.SelectMany(x => x.AnimatedProperties).SelectMany(x => x.Keyframes));
            document.Commit();
            document.Notify(Change.Values | Change.Selection);
        }
    }
}
