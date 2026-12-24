using Skmr.Editor.Engine.Audio;
using Skmr.Editor.Engine.Codecs;
using Skmr.Editor.Engine.Codecs.Encoders;
using Skmr.Editor.Engine.Containers;
using Skmr.Editor.Engine.Containers.Formats;
using Skmr.Editor.Engine.Containers.Mkv;
using Skmr.Editor.Engine.Containers.Mp4;
using Skmr.Editor.Engine.Renderer;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.Sound;
using System;
using System.IO;
using System.Threading;

namespace Skmr.Editor.MotionGraphics.UI.Export
{
    public enum VideoCodec { H264, Av1 }

    public enum VideoContainer { Mp4, Mkv }

    public record ExportSettings(string Path, VideoCodec Codec, VideoContainer Container);

    public static class VideoExporter
    {
        private const int AudioBitrate = 192_000;

        /// <param name="progress">Receives the number of finished frames</param>
        public static void Export(Project project, ExportSettings settings, IProgress<int> progress, CancellationToken cancellation)
        {
            // An existing file is only replaced by a complete one
            var temporaryPath = settings.Path + ".part";
            try
            {
                Write(project, settings, temporaryPath, progress, cancellation);
                File.Move(temporaryPath, settings.Path, overwrite: true);
            }
            catch
            {
                File.Delete(temporaryPath);
                throw;
            }
        }

        private static void Write(Project project, ExportSettings settings, string path, IProgress<int> progress, CancellationToken cancellation)
        {
            var (width, height, fps) = (project.Width, project.Height, project.Fps);
            var isH264 = settings.Codec == VideoCodec.H264;

            using IVideoEncoder encoder = isH264 ? new OpenH264Enc(width, height, fps) : new Rav1e(width, height, fps);
            IVideoFormat format = isH264 ? new H264Format() : new Av1Format();

            var mixer = new AudioMixer(ProjectSound.CreateClips(project));
            using var audioEncoder = mixer.Prepare() ? new AacEncoder(AudioMixer.SampleRate, AudioMixer.Channels, AudioBitrate) : null;
            var audioFormat = audioEncoder is null ? null : new AacFormat(audioEncoder.Config, audioEncoder.Delay);

            using var stream = File.Create(path);
            using MediaContainerWriter writer = settings.Container == VideoContainer.Mp4
                ? new Mp4Writer(stream, width, height, fps, video: format, audio: audioFormat)
                : new MkvWriter(stream, width, height, fps, video: format, audio: audioFormat);

            var audio = audioEncoder is null ? null
                : new AudioTrackWriter(mixer, audioEncoder, writer, ProjectSound.ToSamples(project, project.Length));

            var renderer = new Renderer(new RgbaToRgbAdapter(project.CreateSequence()), encoder) { EndFrame = project.Length };
            renderer.FrameRendered = (frame, data) =>
            {
                cancellation.ThrowIfCancellationRequested();
                writer.WriteFrame(frame, data);
                audio?.WriteUntil(ProjectSound.ToSamples(project, frame + 1));
                progress.Report(frame + 1);
            };
            renderer.Render();
            audio?.Complete();
        }
    }
}
