namespace Skmr.Editor.Engine.Containers
{
    /// <summary>
    /// What a container says about the colors of a video, with the numbers of ITU-T H.273. Most codecs store it themselves,
    /// but VP9 for example has no value for HDR.
    /// </summary>
    public readonly record struct VideoColor(int Transfer, int Matrix)
    {
        public const int Unknown = 2;

        public VideoColor() : this(Unknown, Unknown)
        {
        }
    }
}
