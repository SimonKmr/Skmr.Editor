namespace Skmr.Editor.Engine.Audio
{
    /// <summary>A part of the sound of a file at a certain position in the mix. All positions are samples per channel.</summary>
    public class AudioClip(string path)
    {
        public string Path { get; } = path;

        /// <summary>Index in <see cref="AudioFile.GetTracks"/>, for files with several sounds</summary>
        public int Track { get; init; }

        /// <summary>Position in the mix</summary>
        public long Start { get; init; }
        public long Length { get; init; }

        /// <summary>Position in the file at <see cref="Start"/></summary>
        public long SourceStart { get; init; }

        /// <summary>1 is the original volume. Several values are evenly distributed over the clip.</summary>
        public IReadOnlyList<float> Volume { get; init; } = [1];

        /// <summary>Samples per channel from one value of <see cref="Volume"/> to the next</summary>
        public double VolumeInterval { get; init; } = 1;

        private AudioReader? reader;

        // Opened late, because it can take long and because the clip may never be audible
        internal AudioReader Reader => reader ??= new AudioReader(Path, Track);

        internal float GetVolume(long position)
        {
            if (Volume.Count == 1) return Volume[0];

            // Without steps, which would be audible
            var index = Math.Clamp((position - Start) / VolumeInterval, 0, Volume.Count - 1);
            var first = (int)index;
            var second = Math.Min(first + 1, Volume.Count - 1);
            return Volume[first] + (Volume[second] - Volume[first]) * (float)(index - first);
        }
    }
}
