using Skmr.Editor.Engine.Audio;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
            AddClips(result, project, project.GetLayers(project.Current, project.Content), [project.Current], 0, 0, project.Length);
            return result;
        }

        /// <param name="parents">The composition of the layers, and the ones that contain it</param>
        /// <param name="offset">Frame of the project at which the composition of the layers begins</param>
        /// <param name="first">First audible frame of the project</param>
        /// <param name="end">First frame that is not audible anymore</param>
        private static void AddClips(List<AudioClip> result, Project project, IEnumerable<Layer> layers, ImmutableStack<Composition> parents, int offset, int first, int end)
        {
            foreach (var layer in layers)
            {
                if (!layer.IsShown) continue;
                var layerFirst = Math.Max(first, offset + layer.Start);
                var layerEnd = Math.Min(end, offset + layer.End);
                if (layerFirst >= layerEnd) continue;

                if (layer.Element is Video { VideoPath.Length: > 0 } video) AddClip(result, project, layer, video.VideoPath, video.VideoStart, offset, layerFirst, layerEnd);
                else if (layer.Element is Audio { AudioPath.Length: > 0 } audio) AddClip(result, project, layer, audio.AudioPath, audio.AudioStart, offset, layerFirst, layerEnd);
                else if (layer.Element is Graphic graphic)
                {
                    graphic.Context = graphic.Context with { Parents = parents };
                    if (graphic.Source is not Composition source) continue;
                    var begin = offset + layer.Start - graphic.SourceFrame;
                    AddClips(result, project, graphic.GetLayers(), parents.Push(source), begin, Math.Max(layerFirst, begin), Math.Min(layerEnd, begin + source.Length));
                }
            }
        }

        private static void AddClip(List<AudioClip> result, Project project, Layer layer, string path, float sourceStart, int offset, int first, int end)
        {
            var volume = layer.AnimatedProperties.First(x => x.Name == nameof(Video.Volume));
            var values = Enumerable.Range(first - offset, volume.IsAnimated ? end - first : 1)
                .Select(x => (float)Math.Max(0, volume.GetValue(x)[0] / 100)).ToArray();
            if (values.All(x => x == 0)) return;

            var start = ToSamples(project, first);
            result.Add(new AudioClip(path)
            {
                Start = start,
                Length = ToSamples(project, end) - start,
                SourceStart = (long)Math.Round((sourceStart + (first - offset - layer.Start) / (double)project.Fps) * AudioMixer.SampleRate),
                Volume = values,
                VolumeInterval = AudioMixer.SampleRate / (double)project.Fps,
            });
        }
    }
}
