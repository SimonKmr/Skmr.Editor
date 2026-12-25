namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>Graphics and videos can be on both of the visible kinds, they only differ in their height</summary>
    public enum TrackKind { Graphic, Video, Audio }

    /// <summary>
    /// A row of the video that contains any number of layers one after the other, there they are called clips.
    /// </summary>
    public class VideoTrack(string name, TrackKind kind)
    {
        public string Name { get; set; } = name;
        public TrackKind Kind { get; } = kind;
        public bool IsAudio => Kind == TrackKind.Audio;

        /// <summary>Otherwise its clips are neither visible nor audible</summary>
        public bool IsVisible { get; set; } = true;

        /// <summary>Whether its clips follow when others are trimmed or deleted with ripple</summary>
        public bool IsRippling { get; set; } = true;
    }
}
