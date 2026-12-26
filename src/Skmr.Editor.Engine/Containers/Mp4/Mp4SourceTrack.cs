namespace Skmr.Editor.Engine.Containers.Mp4
{
    /// <summary>
    /// Position of an encoded frame. The data is loaded with <see cref="Mp4Reader.ReadFrame"/>.
    /// </summary>
    /// <param name="Timestamp">
    /// Time at which the frame is displayed or played. Negative for frames that are only needed for decoding,
    /// for example the delay of audio encoders.
    /// </param>
    public readonly record struct Mp4Frame(TimeSpan Timestamp, bool IsKeyFrame, long Position, int Size);

    /// <summary>A track of a file that is read</summary>
    public class Mp4SourceTrack
    {
        /// <summary>For example "vide" or "soun"</summary>
        public string Handler { get; internal set; } = "";

        /// <summary>Of the track, or of the program that wrote it. Empty if the file contains neither</summary>
        public string Name { get; internal set; } = "";
        public bool IsVideo => Handler == "vide";
        public bool IsAudio => Handler == "soun";

        /// <summary>Four characters that identify the codec, for example "avc1"</summary>
        public string SampleEntry { get; internal set; } = "";

        /// <summary>Codec configuration, for H.264 and H.265 the content of avcC and hvcC, for AAC the AudioSpecificConfig. Empty for other codecs.</summary>
        public byte[] Configuration { get; internal set; } = [];

        /// <summary>Only for videos, of the stored pictures before the rotation</summary>
        public int Width { get; internal set; }
        public int Height { get; internal set; }

        /// <summary>Only for sound. It can differ from the one of the codec, which is the correct one.</summary>
        public double SamplingFrequency { get; internal set; }
        public int Channels { get; internal set; }
        public int BitsPerSample { get; internal set; }

        /// <summary>
        /// The codec of the entries "mp4a" and "mp4v", which stand for all codecs of MPEG and some others. 0 if the file does not contain it
        /// </summary>
        public int ObjectType { get; internal set; }

        /// <summary>The profile, for example "8.4", null for videos without it</summary>
        public string? DolbyVision { get; internal set; }

        /// <summary>How far the pictures have to be turned clockwise to display them, 0, 90, 180 or 270 degrees</summary>
        public int Rotation { get; internal set; }

        /// <summary>Only for videos</summary>
        public VideoColor Color { get; internal set; } = new();

        /// <summary>Without cuts, zero if the file does not contain it</summary>
        public TimeSpan Duration { get; internal set; }

        /// <summary>In the order in which they have to be decoded</summary>
        public IReadOnlyList<Mp4Frame> Frames { get; internal set; } = [];
    }
}
