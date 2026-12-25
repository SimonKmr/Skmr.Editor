using Skmr.Editor.MotionGraphics.Elements;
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

        /// <inheritdoc cref="ClipTrack.GetFade"/>
        /// <remarks>A sound fades together with its picture if it does not overlap with another one on its own track.</remarks>
        public (int First, int Last) GetFade(Layer clip)
        {
            var start = GetFadeSource(clip, isStart: true);
            var end = GetFadeSource(clip, isStart: false);
            return (Math.Min(GetOwnFade(start).First, clip.End), Math.Max(GetOwnFade(end).Last, clip.Start));
        }

        private (int First, int Last) GetOwnFade(Layer clip) => ClipTrack.GetFade(clip, GetPrevious(clip), GetNext(clip));

        private bool IsOverlapping(Layer clip, bool isStart) => isStart ? ClipTrack.IsOverlapping(GetPrevious(clip), clip) : ClipTrack.IsOverlapping(clip, GetNext(clip));

        /// <returns>The clip itself, or the picture that decides how the sound fades</returns>
        public Layer GetFadeSource(Layer clip, bool isStart)
        {
            if (clip.Group == 0 || clip.Track is not { IsAudio: true } || IsOverlapping(clip, isStart)) return clip;
            var pictures = GetGrouped(clip, isStart).Where(x => x.Track is { IsAudio: false }).ToArray();
            // Other pictures of the group, for example titles, only decide if the sound does not belong to one of them
            var own = pictures.FirstOrDefault(x => IsSameFile(x, clip));
            if (own is null) return pictures.FirstOrDefault(x => IsOverlapping(x, isStart)) ?? clip;
            return IsOverlapping(own, isStart) || (isStart ? own.FadeInLength : own.FadeOutLength) > 0 ? own : clip;
        }

        /// <returns>The clip, and the sound or the picture that belongs to it and begins or ends at the same time</returns>
        public IEnumerable<Layer> GetFadePartners(Layer clip, bool isStart) => clip.Group == 0 ? [clip]
            : GetGrouped(clip, isStart).Where(x => x.Track?.IsAudio != clip.Track?.IsAudio && IsSameFile(x, clip)).Prepend(clip);

        private IEnumerable<Layer> GetGrouped(Layer clip, bool isStart)
            => Layers.Where(x => x != clip && x.Group == clip.Group && (isStart ? x.Start == clip.Start : x.End == clip.End));

        private static bool IsSameFile(Layer first, Layer second)
        {
            static string? GetPath(Layer clip) => clip.Element switch { Video video => video.VideoPath, Audio audio => audio.AudioPath, _ => null };
            return GetPath(first) is { Length: > 0 } path && path == GetPath(second);
        }

        /// <returns>
        /// The clip that decides with <see cref="Layer.Fade"/> how this one fades from the previous one or into the next one, the later one of both.
        /// null if there is no other one, it can fade in or out on its own then.
        /// </returns>
        public Layer? GetTransition(Layer clip, bool isStart)
        {
            var source = GetFadeSource(clip, isStart);
            return !IsOverlapping(source, isStart) ? null : isStart ? source : GetNext(source);
        }

        /// <returns>How the clip fades at one of its ends, null if it does not</returns>
        public Easing? GetFadeEasing(Layer clip, bool isStart)
        {
            if (GetTransition(clip, isStart) is Layer later) return later.Fade;
            var (first, last) = GetFade(clip);
            if (isStart ? first == clip.Start : last == clip.End) return null;
            var source = GetFadeSource(clip, isStart);
            return isStart ? source.Fade : source.FadeOut;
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
                layer.FadeInLength = Convert(layer.FadeInLength);
                layer.FadeOutLength = Convert(layer.FadeOutLength);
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
