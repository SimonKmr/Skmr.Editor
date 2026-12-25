using Skmr.Editor.Engine.Codecs;

namespace Skmr.Editor.Engine.Video
{
    /// <summary>
    /// Decodes any frame of a video. Consecutive frames are fast, for others the decoder has to
    /// start again at the previous key frame.
    /// </summary>
    public class VideoReader : IDisposable
    {
        private IPictureDecoder? decoder;
        private int nextDecodingIndex;
        private bool hasPicture;
        private DecodedPicture current;

        // The times of the container can have another order than the pictures of the decoder. Those that come too early wait here,
        // sorted by their index, until the ones before them were returned. If more wait than any codec allows, one is missing.
        private const int MaximumEarlyPictures = 16;
        private readonly SortedList<int, DecodedPicture> earlyPictures = [];
        private DecodedPicture unusedPicture;
        private int nextIndex;
        private InvalidDataException? readingError;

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
            decoder = File.CreateDecoder();
            nextDecodingIndex = File.GetStart(index);
            nextIndex = nextDecodingIndex == 0 ? 0 : File.GetDisplayIndex(nextDecodingIndex);
            earlyPictures.Clear();
            readingError = null;
            CurrentIndex = -1;
        }

        /// <summary>
        /// Decodes the next frame in the order in which they are displayed.
        /// </summary>
        /// <returns>False at the end of the video</returns>
        public bool TryReadNext(out DecodedPicture picture)
        {
            decoder ??= File.CreateDecoder();

            while (earlyPictures.Count == 0 || earlyPictures.Keys[0] != nextIndex && earlyPictures.Count < MaximumEarlyPictures)
            {
                if (!TryDecodeNext(out picture)) break;

                hasPicture = true;
                picture = picture with { Rotation = File.Rotation };
                var index = File.GetDisplayIndex((int)picture.Timestamp);
                if (index == nextIndex) return Complete(index, picture);

                // Later ones were already returned if it is before the next one
                if (index < nextIndex || earlyPictures.ContainsKey(index)) continue;
                earlyPictures.Add(index, picture.Copy(unusedPicture));
                unusedPicture = default;
            }

            if (earlyPictures.Count > 0)
            {
                var (index, early) = (earlyPictures.Keys[0], earlyPictures.Values[0]);
                earlyPictures.RemoveAt(0);
                picture = early;
                Complete(index, picture);
                unusedPicture = early;
                return true;
            }

            picture = default;
            if (readingError is not null) throw new InvalidDataException(readingError.Message, readingError);
            if (!hasPicture) throw new InvalidDataException($"The video could not be decoded (error {decoder.Errors:X})");
            return false;
        }

        // Not in the order in which they are displayed
        private bool TryDecodeNext(out DecodedPicture picture)
        {
            while (nextDecodingIndex < File.EncodedFrameCount && readingError is null)
            {
                var index = nextDecodingIndex++;
                try
                {
                    if (decoder!.TryDecode(File.Read(index), index, out picture)) return true;
                }
                catch (InvalidDataException e)
                {
                    // The file is incomplete, but the pictures in the decoder are not
                    readingError = e;
                }
            }
            return decoder!.TryFlush(out picture);
        }

        private bool Complete(int index, DecodedPicture picture)
        {
            current = picture;
            CurrentIndex = index;
            nextIndex = index + 1;
            return true;
        }

        public void Dispose()
        {
            decoder?.Dispose();
            decoder = null;
            earlyPictures.Clear();
            CurrentIndex = -1;
            GC.SuppressFinalize(this);
        }
    }
}
