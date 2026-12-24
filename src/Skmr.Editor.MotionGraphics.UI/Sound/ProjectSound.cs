using Skmr.Editor.Engine.Audio;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Sound
{
    /// <summary>Translates the layers of a project into clips for the mixer of the engine.</summary>
    internal static class ProjectSound
    {
        public static long ToSamples(Project project, int frame) => (long)frame * AudioMixer.SampleRate / project.Fps;

        /// <summary>The clips do not refer to the project, which can therefore be edited while they are used.</summary>
        public static IReadOnlyList<AudioClip> CreateClips(Project project)
        {
            var result = new List<AudioClip>();
            foreach (var layer in project.Layers)
            {
                if (!layer.IsVisible || layer.Element is not Video { VideoPath.Length: > 0 } video) continue;

                // Outside of the composition nothing is audible
                var first = Math.Max(0, layer.Start);
                var end = Math.Min(project.Length, layer.End);
                if (first >= end) continue;

                var volume = layer.AnimatedProperties.First(x => x.Name == nameof(Video.Volume));
                var values = Enumerable.Range(first, volume.IsAnimated ? end - first : 1)
                    .Select(x => (float)Math.Max(0, volume.GetValue(x)[0] / 100)).ToArray();
                if (values.All(x => x == 0)) continue;

                var start = ToSamples(project, first);
                var videoStart = video.VideoStart + (first - layer.Start) / (double)project.Fps;
                result.Add(new AudioClip(video.VideoPath)
                {
                    Start = start,
                    Length = ToSamples(project, end) - start,
                    SourceStart = (long)Math.Round(videoStart * AudioMixer.SampleRate),
                    Volume = values,
                    VolumeInterval = AudioMixer.SampleRate / (double)project.Fps,
                });
            }
            return result;
        }
    }
}
