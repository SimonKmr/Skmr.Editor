namespace Skmr.Editor.Engine.Codecs.Apis.Rav1e
{
    public enum ChromaSampling
    {
        Cs420,
        Cs422,
        Cs444,
        Cs400,
    }

    public enum ChromaSamplePosition
    {
        Unknown,
        Vertical,
        Colocated,
    }

    public enum PixelRange
    {
        /// Studio swing, 16 to 235
        Limited,
        /// Full swing, 0 to 255
        Full,
    }

    // The values of the following enums are defined by ITU-T H.273, only the common ones are listed

    public enum MatrixCoefficients
    {
        Identity = 0,
        BT709 = 1,
        Unspecified = 2,
        BT601 = 6,
        BT2020NCL = 9,
    }

    public enum ColorPrimaries
    {
        BT709 = 1,
        Unspecified = 2,
        BT601 = 6,
        BT2020 = 9,
    }

    public enum TransferCharacteristics
    {
        BT709 = 1,
        Unspecified = 2,
        BT601 = 6,
        SRGB = 13,
    }
}
