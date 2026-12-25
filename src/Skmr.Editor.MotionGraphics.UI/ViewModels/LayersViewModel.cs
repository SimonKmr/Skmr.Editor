using Skmr.Editor.Engine.Video;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>The selected layer and everything that can be done with whole layers</summary>
    public class LayersViewModel
    {
        private readonly DocumentViewModel document;

        public Layer? Selected { get; private set; }

        /// <summary>For <see cref="ClipsViewModel.Selection"/>, the only one that changes it</summary>
        internal List<Layer> Marked { get; } = [];

        /// <summary>A layer was added or deleted</summary>
        public event Action? ListChanged;

        public LayersViewModel(DocumentViewModel document)
        {
            this.document = document;
            document.CompositionOpened += () => Selected = document.Project.Current == document.Project.Main ? null : document.Project.Layers.FirstOrDefault();
            document.LayersReplaced += (old, _) => Selected = document.Project.Layers.ElementAtOrDefault(old.ToList().IndexOf(Selected!));
            document.Restored += OnRestored;
        }

        // Finds the same layers in the new project
        private void OnRestored(Project old)
        {
            var layers = document.Project.Layers;
            if (document.Project.Current == document.Project.Main)
            {
                if (Selected is null)
                {
                    Marked.Clear();
                    return;
                }
                var found = FindClips(old, layers);
                var marked = Marked.Select(found.GetValueOrDefault).OfType<Layer>().ToArray();
                Marked.Clear();
                Marked.AddRange(marked);
                Selected = found.GetValueOrDefault(Selected);
                return;
            }
            if (old.Layers.Count == layers.Count)
            {
                for (int i = 0; i < layers.Count; i++) layers[i].IsExpanded = old.Layers[i].IsExpanded;
            }

            var index = Selected is null ? -1 : old.Layers.IndexOf(Selected);
            Selected = layers.ElementAtOrDefault(Math.Min(index, layers.Count - 1));
        }

        // The clips are sorted by their time, therefore the changed ones can be at another place
        private static Dictionary<Layer, Layer> FindClips(Project old, List<Layer> clips)
        {
            var result = new Dictionary<Layer, Layer>();
            var before = old.Main.Layers.ToList();
            var after = clips.ToList();
            void Match(Func<Layer, string> getKey)
            {
                var found = after.ToLookup(getKey);
                foreach (var group in before.GroupBy(getKey))
                {
                    // Otherwise it is not clear which ones were added or deleted
                    if (found[group.Key].Count() != group.Count()) continue;
                    foreach (var (x, y) in group.Zip(found[group.Key])) result.Add(x, y);
                }
                var used = result.Values.ToHashSet();
                before.RemoveAll(result.ContainsKey);
                after.RemoveAll(used.Contains);
            }

            Match(x => x.Track!.Name + Project.SaveLayer(x));
            // Moved, the parts of a file still begin at different times
            Match(x => $"{x.Type} {x.Name} {x.End - x.Start} {Project.SaveLayer(x)["properties"]}");
            Match(x => $"{x.Type} {x.Name}");
            return result;
        }

        public Layer Add(string type)
        {
            var layer = document.Project.CreateLayer(type);
            AddAt(Selected is null ? 0 : document.Project.Layers.IndexOf(Selected), layer);
            return layer;
        }

        /// <summary>Uses another composition at the playhead. It can be used any number of times.</summary>
        public void AddGraphic(Composition composition, int frame)
        {
            var layer = document.Project.CreateLayer(nameof(Graphic));
            var graphic = (Graphic)layer.Element;
            layer.Name = graphic.Composition = composition.Name;
            graphic.Text = composition.Name;
            layer.Start = frame;
            layer.End = Math.Max(frame + 1, Math.Min(frame + composition.Length, document.Project.Length));
            // The properties are only needed for some of them
            layer.IsExpanded = false;
            AddAt(Selected is null ? 0 : document.Project.Layers.IndexOf(Selected), layer);
        }

        public void Duplicate()
        {
            if (Selected is null) return;
            AddAt(document.Project.Layers.IndexOf(Selected), document.Project.LoadLayer(Project.SaveLayer(Selected)));
        }

        private void AddAt(int index, Layer layer)
        {
            layer.Name = GetFreeName(layer.Name);
            document.Project.Layers.Insert(Math.Max(0, index), layer);
            Selected = layer;
            ListChanged?.Invoke();
            document.Commit();
            document.Notify(Change.Values | Change.Structure | Change.Selection);
        }

        private string GetFreeName(string name)
        {
            // A number at the end only belongs to the copies if there is such a layer
            if (document.Project.Layers.All(x => x.Name != name)) return name;

            var parts = name.Split(' ');
            if (parts.Length > 1 && int.TryParse(parts[^1], out _)) name = string.Join(' ', parts[..^1]);

            var result = name;
            for (int i = 2; document.Project.Layers.Any(x => x.Name == result); i++) result = $"{name} {i}";
            return result;
        }

        public void Delete()
        {
            if (Selected is null) return;

            var index = document.Project.Layers.IndexOf(Selected);
            document.Project.Layers.RemoveAt(index);
            Selected = document.Project.Layers.ElementAtOrDefault(Math.Min(index, document.Project.Layers.Count - 1));
            ListChanged?.Invoke();
            document.Commit();
            document.Notify(Change.Values | Change.Structure | Change.Selection);
        }

        /// <param name="offset">Negative to move the layer to the front</param>
        public void Move(int offset)
        {
            if (Selected is null) return;

            var index = document.Project.Layers.IndexOf(Selected);
            MoveTo(Selected, Math.Max(0, offset > 0 ? index + offset + 1 : index + offset));
        }

        /// <summary>Changes the order of the layers.</summary>
        /// <param name="target">The layer is placed in front of the one that has this index now</param>
        public void MoveTo(Layer layer, int target)
        {
            var layers = document.Project.Layers;
            var index = layers.IndexOf(layer);
            if (index < 0) return;

            if (target > index) target--;
            target = Math.Min(target, layers.Count - 1);
            if (target == index) return;

            layers.RemoveAt(index);
            layers.Insert(target, layer);
            document.Commit();
            document.Notify(Change.Values | Change.Structure);
        }

        public void Select(Layer? layer)
        {
            if (layer == Selected) return;
            Selected = layer;
            document.Notify(Change.Selection);
        }

        public void ToggleVisibility(Layer layer)
        {
            layer.IsVisible = !layer.IsVisible;
            document.Commit();
            document.Notify(Change.Values);
        }

        public void ToggleExpanded(Layer layer)
        {
            layer.IsExpanded = !layer.IsExpanded;
            document.Notify(Change.Structure);
        }

        public void Rename(Layer layer, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || layer.Name == name) return;
            layer.Name = name.Trim();
            document.Commit();
            document.Notify(Change.Structure);
        }

        /// <summary>
        /// Sets the file of a video layer and gives the layer the length of the video, as far as the composition allows it.
        /// </summary>
        public async Task SetVideo(Layer layer, string path)
        {
            var video = (Video)layer.Element;
            video.VideoPath = path;
            document.Notify(Change.Values);

            try
            {
                // Large files take a moment
                var file = await Task.Run(() => VideoFile.Open(path));
                if (video.VideoPath != path || !document.Project.Layers.Contains(layer)) return;

                var length = Math.Max(1, Math.Round((file.Duration.TotalSeconds - video.VideoStart) * document.Project.Fps));
                layer.End = (int)Math.Min(layer.Start + length, Math.Max(document.Project.Length, layer.Start + 1));
            }
            catch (Exception)
            {
                // The preview shows the reason
            }
            document.Commit();
            document.Notify(Change.Values);
        }

        /// <summary>Moves the layer together with its keyframes.</summary>
        public void MoveTime(Layer layer, int offset)
        {
            // At least one frame remains in the composition
            offset = Math.Clamp(offset, 1 - layer.End, document.Project.Length - 1 - layer.Start);

            // Keyframes can not be before the first frame
            var first = layer.AnimatedProperties.SelectMany(x => x.Keyframes).Select(x => x.Frame).DefaultIfEmpty(int.MaxValue).Min();
            if (offset < 0 && first != int.MaxValue) offset = Math.Max(offset, -first);

            layer.Shift(offset);
            document.Notify(Change.Values);
        }

        /// <summary>Changes the visible range, the content stays where it is.</summary>
        public void Trim(Layer layer, int? start = null, int? end = null)
        {
            if (start is int s)
            {
                s = Math.Clamp(s, Math.Min(0, layer.Start), layer.End - 1);
                if (layer.Element is ITimedElement timed)
                {
                    // There is nothing to show before the video or the graphic begins
                    var fps = (float)document.Project.Fps;
                    s = Math.Max(s, layer.Start - (int)Math.Round(timed.SourceStart * fps));
                    timed.SourceStart = Math.Max(0, timed.SourceStart + (s - layer.Start) / fps);
                }
                layer.Start = s;
            }
            if (end is int e) layer.End = Math.Clamp(e, layer.Start + 1, Math.Max(document.Project.Length, layer.End));
            document.Notify(Change.Values);
        }
    }
}
