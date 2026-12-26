using Skmr.Editor.Engine.Audio;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
            public volatile bool IsMixing;

            // For which it is known if they can be heard, or that are being opened
            public HashSet<(string Path, int Track)> Sounds = [];
            public bool IsDeviceLost;
        }

        private ISoundOutput? output;
        private Session? session;

        /// <summary>The files are still being opened</summary>
        public bool IsStarting { get; private set; }

        /// <summary>Time since the start that was already audible, null without sound</summary>
        public TimeSpan? Position => output is null ? null : TimeSpan.FromSeconds(output.Position / (double)AudioMixer.SampleRate);

        /// <summary>The next sound is being read, which takes long if a disk has to start first. The device waits for it.</summary>
        internal bool IsMixing => session?.IsMixing == true;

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
            current.Sounds = [.. first.Clips.Select(x => (x.Path, x.Track))];
            if (first.Clips.Count == 0) return;

            IsStarting = true;
            current.Mixer = first;
            var hasSound = await Task.Run(first.Prepare);
            if (session != current) return;

            void Fill(float[] samples)
            {
                current.IsMixing = true;
                Mix(samples);
                current.IsMixing = false;
            }

            void Mix(float[] samples)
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
                    current.IsDeviceLost = true;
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
            if (session.IsDeviceLost) return true;
            // Without a device all of the files were silent, or they are still being opened
            if (output is null && next.Clips.Any(x => !session.Sounds.Contains((x.Path, x.Track)))) return false;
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
            if (session is not null) session.IsDeviceLost = true;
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
