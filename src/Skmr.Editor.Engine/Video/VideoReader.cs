using Skmr.Editor.Engine.Codecs;
using Skmr.Editor.Engine.Codecs.Decoders;

namespace Skmr.Editor.Engine.Video
{
    /// <summary>
    /// Decodes any frame of a video. Consecutive frames are fast, for others the decoder has to
    /// start again at the previous key frame.
    /// </summary>
    public class VideoReader : IDisposable
    {
        private OpenH264Dec? decoder;
        private int nextDecodingIndex;
        private bool hasPicture;
        private DecodedPicture current;

        public VideoFile File { get; }

        /// <summary>The last frame that was decoded, -1 if there is none</summary>
        public int CurrentIndex { get; private set; } = -1;

        public VideoReader(string path) : this(VideoFile.Open(path))
        {
        }

        public VideoReader(VideoFile file) => File = file;

        /// <summary>
        /// Decodes until the frame is reached.
        /// </summary>
        /// <param name="picture">Valid until the next call</param>
        /// <returns>False if the frame is damaged and there is none after it</returns>
        public bool TryRead(int index, out DecodedPicture picture)
        {
            if (index == CurrentIndex)
            {
                picture = current;
                return true;
            }

            Seek(index);
            while (TryReadNext(out picture))
            {
                if (CurrentIndex >= index) return true;
            }
            return false;
        }

        /// <summary>True if reading the frame does not require to start again at a key frame</summary>
        internal bool CanContinue(int index)
        {
            return index == CurrentIndex || decoder is not null && index > CurrentIndex && File.GetStart(index) <= nextDecodingIndex;
        }

        /// <summary>
        /// Prepares reading of the frame, afterwards <see cref="TryReadNext"/> has to be called until it is reached.
        /// </summary>
        public void Seek(int index)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, File.FrameCount);

            if (CanContinue(index)) return;

            decoder?.Dispose();
            decoder = null;
            decoder = new OpenH264Dec();
            nextDecodingIndex = File.GetStart(index);
            CurrentIndex = -1;
        }

        /// <summary>
        /// Decodes the next frame in the order in which they are displayed.
        /// </summary>
        /// <returns>False at the end of the video</returns>
        public bool TryReadNext(out DecodedPicture picture)
        {
            decoder ??= new OpenH264Dec();

            while (nextDecodingIndex < File.FrameCount)
            {
                var index = nextDecodingIndex++;
                if (decoder.TryDecode(File.Read(index), index, out picture)) return Complete(ref picture);
            }
            if (decoder.TryFlush(out picture)) return Complete(ref picture);

            if (!hasPicture) throw new InvalidDataException($"The video could not be decoded (error {decoder.Errors:X})");
            return false;
        }

        private bool Complete(ref DecodedPicture picture)
        {
            picture = picture with { Rotation = File.Rotation };
            hasPicture = true;
            current = picture;
            CurrentIndex = File.GetDisplayIndex((int)picture.Timestamp);
            return true;
        }

        public void Dispose()
        {
            decoder?.Dispose();
            decoder = null;
            CurrentIndex = -1;
            GC.SuppressFinalize(this);
        }
    }
}
