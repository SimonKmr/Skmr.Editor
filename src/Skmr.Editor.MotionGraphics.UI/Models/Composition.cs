using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>Layers together with their length. A project contains the one of the video and any number of motion graphics, which can be used as templates.</summary>
    public class Composition(string name)
    {
        /// <summary>Templates are found by their name</summary>
        public string Name { get; set; } = name;

        /// <summary>In frames</summary>
        public int Length { get; set; } = 300;

        /// <summary>The first layer is in front</summary>
        public List<Layer> Layers { get; } = [];

        /// <summary>Only used by the video, where every layer belongs to one of them. The first one is in front.</summary>
        public List<VideoTrack> Tracks { get; } = [];

        public IEnumerable<Layer> GetClips(VideoTrack track) => Layers.Where(x => x.Track == track);

        #region Limits

        /// <returns>The clips of the same track that begin earlier, the closest one first</returns>
        private Layer[] GetEarlier(Layer clip) => [.. GetClips(clip.Track!).Where(x => x != clip && x.Start < clip.Start).OrderByDescending(x => x.Start)];

        private Layer[] GetLater(Layer clip) => [.. GetClips(clip.Track!).Where(x => x != clip && x.Start > clip.Start).OrderBy(x => x.Start)];

        /// <returns>The clip before it on the same track, null if it is the first one</returns>
        public Layer? GetPrevious(Layer clip) => GetEarlier(clip).FirstOrDefault();

        public Layer? GetNext(Layer clip) => GetLater(clip).FirstOrDefault();

        /// <returns>
        /// The end of the fade at the beginning of the clip, and the beginning of the one at its end. Without fades these are its start and its end.
        /// A sound fades together with the picture of its group if there is no other one on its own track.
        /// </returns>
        public (int First, int Last) GetFade(Layer clip)
        {
            var (first, last) = GetOwnFade(clip);
            if (clip.Group == 0 || clip.Track is not { IsAudio: true }) return (first, last);
            var pictures = Layers.Where(x => x.Group == clip.Group && x.Track is { IsAudio: false }).ToArray();
            if (first == clip.Start && pictures.FirstOrDefault(x => x.Start == clip.Start) is Layer start) first = Math.Min(GetOwnFade(start).First, clip.End);
            if (last == clip.End && pictures.FirstOrDefault(x => x.End == clip.End) is Layer end) last = Math.Max(GetOwnFade(end).Last, clip.Start);
            return (first, last);
        }

        private (int First, int Last) GetOwnFade(Layer clip)
            => (Math.Max(clip.Start, GetPrevious(clip)?.End ?? 0), Math.Min(clip.End, GetNext(clip)?.Start ?? int.MaxValue));

        /// <returns>
        /// The clip that decides with <see cref="Layer.Fade"/> how the fade at the start or the end of this one looks, the later one of both.
        /// null if there is no fade.
        /// </returns>
        public Layer? GetFadeOwner(Layer clip, bool isStart)
        {
            Layer? GetOwn(Layer x) => isStart ? GetPrevious(x)?.End > x.Start ? x : null : GetNext(x) is Layer next && next.Start < x.End ? next : null;
            if (GetOwn(clip) is Layer owner) return owner;
            if (clip.Group == 0 || clip.Track is not { IsAudio: true }) return null;
            var picture = Layers.FirstOrDefault(x => x.Group == clip.Group && x.Track is { IsAudio: false } && (isStart ? x.Start == clip.Start : x.End == clip.End));
            return picture is null ? null : GetOwn(picture);
        }

        /// <returns>Where the clip can begin without covering another one completely, see <see cref="ClipTrack.IsPossible"/></returns>
        public (int Minimum, int Maximum) GetStartRange(Layer clip)
        {
            var earlier = GetEarlier(clip);
            var minimum = earlier.Length == 0 ? 0 : earlier[0].Start + 1;
            if (earlier.Length > 1) minimum = Math.Max(minimum, earlier[1].End);
            return (minimum, Math.Min(clip.End, GetNext(clip)?.Start ?? int.MaxValue) - 1);
        }

        /// <returns>Where the clip can end, like <see cref="GetStartRange"/></returns>
        public (int Minimum, int Maximum) GetEndRange(Layer clip)
        {
            var later = GetLater(clip);
            var maximum = later.Length == 0 ? Project.MaximumLength : later[0].End - 1;
            if (later.Length > 1) maximum = Math.Min(maximum, later[1].Start);
            return (Math.Max(clip.Start, GetPrevious(clip)?.End ?? 0) + 1, maximum);
        }

        #endregion

        /// <summary>Gives the layers the order of their tracks.</summary>
        public void SortClips()
        {
            var sorted = Layers.OrderBy(x => Tracks.IndexOf(x.Track!)).ThenBy(x => x.Start).ToArray();
            Layers.Clear();
            Layers.AddRange(sorted);
        }

        /// <summary>Has to be called after the clips of the video were changed, it ends with the last one.</summary>
        public void UpdateClips(int emptyLength)
        {
            SortClips();
            Length = Layers.Select(x => x.End).DefaultIfEmpty(emptyLength).Max();
        }

        /// <summary>Keeps the time of everything when the frame rate was changed.</summary>
        public void Retime(double factor)
        {
            int Convert(int frame) => (int)Math.Round(frame * factor);
            var tracks = Tracks.Select(x => GetClips(x).OrderBy(clip => clip.Start).ToArray())
                .Select(x => x.Select((clip, i) => (Clip: clip, IsOverlapping: i > 0 && clip.Start < x[i - 1].End)).ToArray()).ToArray();
            Length = Math.Clamp(Convert(Length), 1, Project.MaximumLength);
            foreach (var layer in Layers)
            {
                layer.Start = Convert(layer.Start);
                layer.End = Math.Max(layer.Start + 1, Convert(layer.End));
                foreach (var property in layer.AnimatedProperties)
                {
                    foreach (var keyframe in property.Keyframes) keyframe.Frame = Convert(keyframe.Frame);
                    // With a lower frame rate several of them can be at the same frame
                    var unique = property.Keyframes.GroupBy(x => x.Frame).Select(x => x.Last()).ToArray();
                    property.RemoveKeyframes(x => !unique.Contains(x));
                }
            }
            foreach (var clips in tracks) Separate(clips);
        }

        // Very short clips became longer, which must not lead to more overlaps
        private static void Separate((Layer Clip, bool IsOverlapping)[] clips)
        {
            for (int i = 1; i < clips.Length; i++)
            {
                var (clip, previous) = (clips[i].Clip, clips[i - 1].Clip);
                var minimum = clips[i].IsOverlapping ? previous.Start + 1 : previous.End;
                if (i > 1) minimum = Math.Max(minimum, clips[i - 2].Clip.End);
                clip.Start = Math.Max(clip.Start, minimum);
                clip.End = Math.Max(clip.End, Math.Max(clip.Start, previous.End) + 1);
            }
        }
    }
}
