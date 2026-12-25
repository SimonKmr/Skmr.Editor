using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Skmr.Editor.MotionGraphics.UI.Rendering
{
    /// <summary>Frames of the video that depend on the same things</summary>
    /// <param name="End">First frame that does not belong to it anymore</param>
    /// <param name="State">null if there is nothing to see</param>
    public record FrameRange(int Start, int End, UInt128? State);

    /// <summary>
    /// Summarizes everything that a frame of the video depends on. As long as it is the same, the frame also looks the same.
    /// Has to be created again after the project was changed.
    /// </summary>
    public class FrameStates(Project project)
    {
        private readonly Dictionary<Layer, string> clips = [];
        private readonly Dictionary<string, string> compositions = [];
        private readonly Dictionary<string, long> files = [];
        private readonly Dictionary<VideoTrack, Layer[]> tracks = project.Main.Tracks.Where(x => !x.IsAudio && x.IsVisible)
            .ToDictionary(x => x, x => project.Main.GetClips(x).Where(clip => clip.IsShown).OrderBy(clip => clip.Start).ToArray());

        /// <summary>All frames of the video, in their order</summary>
        public IReadOnlyList<FrameRange> GetRanges()
        {
            var length = project.Main.Length;
            var borders = new SortedSet<int> { 0, length };
            foreach (var clips in tracks.Values)
            {
                for (int i = 0; i < clips.Length; i++)
                {
                    var (first, last) = GetFade(clips, i);
                    borders.UnionWith([clips[i].Start, first, last, clips[i].End]);
                }
            }
            var frames = borders.Where(x => x >= 0 && x <= length).ToArray();
            return [.. frames.Zip(frames.Skip(1), (start, end) => new FrameRange(start, end, Get(start)))];
        }

        /// <returns>null if there is nothing to see</returns>
        public UInt128? Get(int frame)
        {
            var text = new StringBuilder();
            foreach (var clips in tracks.Values)
            {
                var visible = Enumerable.Range(0, clips.Length).Where(x => frame >= clips[x].Start && frame < clips[x].End).ToArray();
                if (visible.Length == 0) continue;
                text.Append("\ntrack");
                foreach (var i in visible) text.Append('\n').Append(GetClip(clips[i]));

                // Only what matters at this frame, so that trimming a clip does not change all of its frames
                var clip = clips[visible[^1]];
                if (visible.Length > 1)
                {
                    text.Append($"\ncross {clips[visible[0]].End} {clip.Fade}");
                    continue;
                }
                var (first, last) = GetFade(clips, visible[0]);
                if (frame < first) text.Append($"\nin {first} {clip.Fade}");
                else if (frame >= last) text.Append($"\nout {last} {clip.End} {clip.FadeOut}");
            }
            if (text.Length == 0) return null;
            text.Append($"\n{project.Width} {project.Height} {project.Fps}");
            return BinaryPrimitives.ReadUInt128LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        }

        private static (int First, int Last) GetFade(Layer[] clips, int i) => ClipTrack.GetFade(clips[i], clips.ElementAtOrDefault(i - 1), clips.ElementAtOrDefault(i + 1));

        private string GetClip(Layer clip)
        {
            if (clips.TryGetValue(clip, out var result)) return result;
            var json = Project.SaveLayer(clip);
            // They do not change the picture, or are added separately
            foreach (var name in new[] { "name", "group", "end", "fade", "fadeOut", "fadeInLength", "fadeOutLength" }) json.Remove(name);
            (json["properties"] as JObject)?.Remove(nameof(Video.Volume));
            return clips[clip] = Describe(json, [clip]);
        }

        private string GetComposition(string name)
        {
            if (compositions.TryGetValue(name, out var result)) return result;
            // It can not be drawn in itself, a wrong project could still contain that
            compositions[name] = "";
            return compositions[name] = project.FindTemplate(name) is Composition composition ? Describe(Project.SaveComposition(composition), composition.Layers) : "";
        }

        // With everything that is stored somewhere else
        private string Describe(JObject json, IEnumerable<Layer> layers)
        {
            var text = new StringBuilder(json.ToString(Formatting.None));
            foreach (var file in json.Descendants().OfType<JValue>().Where(x => x.Type == JTokenType.String).Select(x => (string)x!).Distinct())
            {
                if (Path.IsPathRooted(file)) text.Append('|').Append(GetFile(file));
            }
            foreach (var graphic in layers.Select(x => x.Element).OfType<Graphic>()) text.Append('|').Append(GetComposition(graphic.Composition));
            return text.ToString();
        }

        private long GetFile(string path)
        {
            if (files.TryGetValue(path, out var time)) return time;
            try
            {
                time = File.GetLastWriteTimeUtc(path).Ticks;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // It is only a text that looks like a path
            }
            return files[path] = time;
        }
    }
}
