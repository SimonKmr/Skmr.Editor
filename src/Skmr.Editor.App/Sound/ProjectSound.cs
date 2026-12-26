using Skmr.Editor.App.Models;
using Skmr.Editor.Engine.Audio;
using Skmr.Editor.Material.Sound;
using Skmr.Editor.MotionGraphics.Elements;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Skmr.Editor.App.Sound
{
    /// <summary>Translates the layers of a project into clips for the mixer of the engine.</summary>
    internal static class ProjectSound
    {
        public static long ToSamples(Project project, int frame) => (long)frame * AudioMixer.SampleRate / project.Fps;

        /// <summary>Repeats the sound of the project at the end.</summary>
        public static void Start(this SoundPlayer player, Project project, int frame)
            => player.Start(CreateClips(project), ToSamples(project, frame), ToSamples(project, project.Length));

        /// <summary>Uses the changed layers. The frame rate and the length have to be the same as at the start.</summary>
        /// <returns>False if it has to be started again</returns>
        public static bool TryUpdate(this SoundPlayer player, Project project) => player.TryUpdate(() => CreateClips(project));

        /// <summary>The clips do not refer to the project, which can therefore be edited while they are used.</summary>
        public static IReadOnlyList<AudioClip> CreateClips(Project project)
        {
            var result = new List<AudioClip>();
            AddClips(result, project, project.GetLayers(project.Current, project.Content), [project.Current], 0, 0, project.Length, null);
            return result;
        }

        /// <param name="parents">The composition of the layers, and the ones that contain it</param>
        /// <param name="offset">Frame of the project at which the composition of the layers begins</param>
        /// <param name="first">First audible frame of the project</param>
        /// <param name="end">First frame that is not audible anymore</param>
        /// <param name="fade">Volume from 0 to 1 at a frame of the project, null if it does not change</param>
        private static void AddClips(List<AudioClip> result, Project project, IEnumerable<Layer> layers, ImmutableStack<Composition> parents, int offset, int first, int end, Func<int, float>? fade)
        {
            foreach (var layer in layers)
            {
                if (!layer.IsShown) continue;
                var layerFirst = Math.Max(first, offset + layer.Start);
                var layerEnd = Math.Min(end, offset + layer.End);
                if (layerFirst >= layerEnd) continue;

                // Only the video has tracks, and it can not be used in another composition
                var layerFade = layer.Track is null ? fade : CreateFade(project.Main, layer);
                if (layer.Element is Video { VideoPath.Length: > 0 } video) AddClip(result, project, layer, video.VideoPath, video.VideoStart, offset, layerFirst, layerEnd, layerFade);
                else if (layer.Element is Audio { AudioPath.Length: > 0 } audio) AddClip(result, project, layer, audio.AudioPath, audio.AudioStart, offset, layerFirst, layerEnd, layerFade);
                else if (layer.Element is Graphic graphic)
                {
                    graphic.Context = graphic.Context with { Parents = parents };
                    if (graphic.Source is not Composition source) continue;
                    var begin = offset + layer.Start - graphic.SourceFrame;
                    AddClips(result, project, graphic.GetLayers(), parents.Push(source), begin, Math.Max(layerFirst, begin), Math.Min(layerEnd, begin + source.Length), layerFade);
                }
            }
        }

        // The sum of both powers stays the same, otherwise the middle would be quieter
        private static Func<int, float>? CreateFade(Composition video, Layer clip)
        {
            var (fadeEnd, fadeStart) = video.GetFade(clip);
            if (fadeEnd == clip.Start && fadeStart == clip.End) return null;
            var start = video.GetFadeEasing(clip, isStart: true) ?? Easing.Linear;
            var end = video.GetFadeEasing(clip, isStart: false) ?? Easing.Linear;
            return frame =>
            {
                double volume = 1;
                if (frame < fadeEnd) volume *= Math.Sin(GetWeight(start, (frame - clip.Start) / (double)(fadeEnd - clip.Start)) * Math.PI / 2);
                if (frame > fadeStart) volume *= Math.Max(0, Math.Cos(GetWeight(end, (frame - fadeStart) / (double)(clip.End - fadeStart)) * Math.PI / 2));
                return (float)volume;
            };
        }

        private static double GetWeight(Easing fade, double time) => Math.Clamp(fade.GetValue(time), 0, 1);

        private static void AddClip(List<AudioClip> result, Project project, Layer layer, string path, float sourceStart, int offset, int first, int end, Func<int, float>? fade)
        {
            var volume = layer.AnimatedProperties.First(x => x.Name == nameof(Video.Volume));
            // One more, so that a fade ends with silence
            var values = Enumerable.Range(first, volume.IsAnimated || fade is not null ? end - first + 1 : 1)
                .Select(x => (float)Math.Max(0, volume.GetValue(x - offset)[0] / 100) * (fade?.Invoke(x) ?? 1)).ToArray();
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
