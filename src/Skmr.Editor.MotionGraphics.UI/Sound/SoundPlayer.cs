using Skmr.Editor.Engine.Audio;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Sound
{
    /// <summary>
    /// Plays the sound of a project, or of single files. Used by the UI thread, only the mixing happens in others.
    /// </summary>
    internal class SoundPlayer
    {
        private WaveOutput? output;

        // Changes with every start, so that an outdated one can be recognized
        private object? session;
        private volatile AudioMixer? mixer;

        /// <summary>The files are still being opened</summary>
        public bool IsStarting { get; private set; }

        /// <summary>Time since the start that was already audible, null without sound</summary>
        public TimeSpan? Position => output is null ? null : TimeSpan.FromSeconds(output.Position / (double)AudioMixer.SampleRate);

        /// <summary>Why something is not audible, null without problems</summary>
        public string? Error { get; private set; }

        /// <summary><see cref="Error"/> changed</summary>
        public event Action? ErrorChanged;

        /// <summary>Repeats the sound of the project at the end.</summary>
        public void Start(Project project, int frame)
            => Start(ProjectSound.CreateClips(project), ProjectSound.ToSamples(project, frame), ProjectSound.ToSamples(project, project.Length));

        /// <param name="position">In samples per channel</param>
        /// <param name="length">After it the sound is repeated, null for silence</param>
        public async void Start(IReadOnlyList<AudioClip> clips, long position, long? length)
        {
            Stop();
            SetError(null);
            if (!OperatingSystem.IsWindows()) return;

            var current = session = new object();
            var first = CreateMixer(clips, current);
            if (first.Clips.Count == 0) return;

            IsStarting = true;
            mixer = first;
            var hasSound = await Task.Run(first.Prepare);
            if (session != current) return;
            IsStarting = false;
            if (!hasSound) return;

            try
            {
                output = new WaveOutput(AudioMixer.SampleRate, samples =>
                {
                    var count = samples.Length / AudioMixer.Channels;
                    if (length is long end)
                    {
                        ReadRepeated(mixer!, position, end, samples);
                        position = (position + count) % end;
                    }
                    else
                    {
                        mixer!.Read(position, samples);
                        position += count;
                    }
                });
            }
            catch (Win32Exception e)
            {
                SetError(e.Message);
            }
        }

        /// <summary>Uses the changed layers. The frame rate and the length have to be the same as at the start.</summary>
        /// <returns>False if it has to be started again</returns>
        public bool TryUpdate(Project project)
        {
            if (session is null || !OperatingSystem.IsWindows()) return true;

            var next = CreateMixer(ProjectSound.CreateClips(project), session);
            if (output is null) return next.Clips.Count == 0 || Error is not null;
            mixer = next;
            return true;
        }

        public void Stop()
        {
            output?.Dispose();
            output = null;
            session = null;
            IsStarting = false;
        }

        public void ClearError() => SetError(null);

        private AudioMixer CreateMixer(IReadOnlyList<AudioClip> clips, object current)
        {
            var context = System.Threading.SynchronizationContext.Current;
            return new AudioMixer(clips)
            {
                ClipFailed = (clip, e) => context?.Post(_ =>
                {
                    if (session == current) SetError($"{Path.GetFileName(clip.Path)}: {e.Message}");
                }, null),
            };
        }

        private static void ReadRepeated(AudioMixer mixer, long position, long length, Span<float> samples)
        {
            while (samples.Length > 0)
            {
                var count = (int)Math.Min(length - position, samples.Length / AudioMixer.Channels) * AudioMixer.Channels;
                mixer.Read(position, samples[..count]);
                samples = samples[count..];
                position = 0;
            }
        }

        private void SetError(string? error)
        {
            if (Error == error) return;
            Error = error;
            ErrorChanged?.Invoke();
        }
    }
}
