using Skmr.Editor.Engine.Audio;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.Sound
{
    /// <summary>
    /// Plays several sounds at once. Used by the UI thread, only the mixing happens in others.
    /// </summary>
    public class SoundPlayer
    {
        // One for every start, so that an outdated one can be recognized. Its output can still need the mixer for a moment
        private class Session
        {
            public volatile AudioMixer Mixer = null!;
        }

        private ISoundOutput? output;
        private Session? session;

        /// <summary>The files are still being opened</summary>
        public bool IsStarting { get; private set; }

        /// <summary>Time since the start that was already audible, null without sound</summary>
        public TimeSpan? Position => output is null ? null : TimeSpan.FromSeconds(output.Position / (double)AudioMixer.SampleRate);

        /// <summary>Why something is not audible, null without problems</summary>
        public string? Error { get; private set; }

        /// <summary><see cref="Error"/> changed</summary>
        public event Action? ErrorChanged;

        /// <param name="position">In samples per channel</param>
        /// <param name="length">After it the sound is repeated, null for silence</param>
        public async void Start(IReadOnlyList<AudioClip> clips, long position, long? length)
        {
            Stop();
            SetError(null);
            var current = session = new Session();
            var first = CreateMixer(clips, current);
            if (first.Clips.Count == 0) return;

            IsStarting = true;
            current.Mixer = first;
            var hasSound = await Task.Run(first.Prepare);
            if (session != current) return;

            void Fill(float[] samples)
            {
                var count = samples.Length / AudioMixer.Channels;
                if (length is long end)
                {
                    ReadRepeated(current.Mixer, position, end, samples);
                    position = (position + count) % end;
                }
                else
                {
                    current.Mixer.Read(position, samples);
                    position += count;
                }
            }

            ISoundOutput? opened = null;
            string? error = null;
            if (hasSound)
            {
                try
                {
                    // Other systems can wait for their server
                    opened = OperatingSystem.IsWindows() ? SoundOutput.Open(AudioMixer.SampleRate, Fill) : await Task.Run(() => SoundOutput.Open(AudioMixer.SampleRate, Fill));
                }
                catch (SoundDeviceException e)
                {
                    error = e.Message;
                }
            }
            if (session != current)
            {
                opened?.Dispose();
                return;
            }
            output = opened;
            IsStarting = false;
            if (error is not null) SetError(error);
        }

        /// <summary>Uses other clips from now on, at the same position. The length has to be the same as at the start.</summary>
        /// <returns>False if it has to be started again</returns>
        public bool TryUpdate(Func<IReadOnlyList<AudioClip>> createClips)
        {
            if (session is null) return true;

            var next = CreateMixer(createClips(), session);
            if (output is null) return next.Clips.Count == 0 || Error is not null;
            session.Mixer = next;
            return true;
        }

        public void Stop()
        {
            output?.Dispose();
            output = null;
            session = null;
            IsStarting = false;
        }

        /// <summary>The device does not play anymore. The clips continue without sound.</summary>
        internal void GiveUp()
        {
            output?.Dispose();
            output = null;
            SetError("The sound device does not respond");
        }

        public void ClearError() => SetError(null);

        private AudioMixer CreateMixer(IReadOnlyList<AudioClip> clips, Session current)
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
