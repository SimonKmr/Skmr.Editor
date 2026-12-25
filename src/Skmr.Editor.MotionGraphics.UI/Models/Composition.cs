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

        /// <summary>
        /// Has to be called after the clips of the video were changed. The layers get the order of their tracks, and the video ends with its last clip.
        /// </summary>
        public void UpdateClips(int emptyLength)
        {
            var sorted = Layers.OrderBy(x => Tracks.IndexOf(x.Track!)).ThenBy(x => x.Start).ToArray();
            Layers.Clear();
            Layers.AddRange(sorted);
            Length = Layers.Select(x => x.End).DefaultIfEmpty(emptyLength).Max();
        }

        /// <summary>Keeps the time of everything when the frame rate was changed.</summary>
        public void Retime(double factor)
        {
            int Convert(int frame) => (int)Math.Round(frame * factor);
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
        }
    }
}
