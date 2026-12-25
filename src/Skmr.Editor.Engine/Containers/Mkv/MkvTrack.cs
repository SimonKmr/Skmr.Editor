namespace Skmr.Editor.Engine.Containers.Mkv
{
    public enum MkvTrackType
    {
        Unknown = 0,
        Video = 1,
        Audio = 2,
        Subtitle = 17,
    }

    public class MkvTrack
    {
        public ulong Number { get; internal set; }
        public MkvTrackType Type { get; internal set; }
        public string CodecId { get; internal set; } = "";
        public byte[] CodecPrivate { get; internal set; } = [];
        public string Name { get; internal set; } = "";
        public string Language { get; internal set; } = "eng";

        /// <summary>Duration of one frame, zero if the file does not contain it</summary>
        public TimeSpan DefaultDuration { get; internal set; }

        /// <summary>
        /// Delay that the encoder added at the beginning, mostly used by audio.
        /// It has to be subtracted from the timestamps for playback.
        /// </summary>
        public TimeSpan CodecDelay { get; internal set; }

        public int Width { get; internal set; }
        public int Height { get; internal set; }

        /// <summary>Only for videos</summary>
        public VideoColor Color { get; internal set; } = new();
        public double SamplingFrequency { get; internal set; }
        public int Channels { get; internal set; }

        internal List<ContentEncoding> Encodings { get; } = new();

        internal class ContentEncoding
        {
            public ulong Scope { get; set; } = 1;
            public ulong Type { get; set; }
            public ulong Algorithm { get; set; }
            public byte[] Settings { get; set; } = [];
        }
    }
}
