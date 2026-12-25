namespace Skmr.Editor.Engine.Containers.Mkv
{
    /// <summary>
    /// IDs of the used EBML elements, including their length marker.
    /// </summary>
    internal enum ElementId : uint
    {
        //https://www.matroska.org/technical/elements.html
        Ebml = 0x1A45DFA3,
        EbmlVersion = 0x4286,
        EbmlReadVersion = 0x42F7,
        EbmlMaxIdLength = 0x42F2,
        EbmlMaxSizeLength = 0x42F3,
        DocType = 0x4282,
        DocTypeVersion = 0x4287,
        DocTypeReadVersion = 0x4285,

        Segment = 0x18538067,
        SeekHead = 0x114D9B74,
        Seek = 0x4DBB,
        SeekId = 0x53AB,
        SeekPosition = 0x53AC,

        Info = 0x1549A966,
        TimestampScale = 0x2AD7B1,
        Duration = 0x4489,
        MuxingApp = 0x4D80,
        WritingApp = 0x5741,

        Tracks = 0x1654AE6B,
        TrackEntry = 0xAE,
        TrackNumber = 0xD7,
        TrackUid = 0x73C5,
        TrackType = 0x83,
        FlagLacing = 0x9C,
        DefaultDuration = 0x23E383,
        Name = 0x536E,
        Language = 0x22B59C,
        CodecId = 0x86,
        CodecPrivate = 0x63A2,
        CodecDelay = 0x56AA,
        SeekPreRoll = 0x56BB,
        Video = 0xE0,
        PixelWidth = 0xB0,
        Colour = 0x55B0,
        MatrixCoefficients = 0x55B1,
        TransferCharacteristics = 0x55BA,
        PixelHeight = 0xBA,
        Audio = 0xE1,
        SamplingFrequency = 0xB5,
        Channels = 0x9F,
        ContentEncodings = 0x6D80,
        ContentEncoding = 0x6240,
        ContentEncodingScope = 0x5032,
        ContentEncodingType = 0x5033,
        ContentCompression = 0x5034,
        ContentCompAlgo = 0x4254,
        ContentCompSettings = 0x4255,

        Cluster = 0x1F43B675,
        Timestamp = 0xE7,
        SimpleBlock = 0xA3,
        BlockGroup = 0xA0,
        Block = 0xA1,
        ReferenceBlock = 0xFB,

        Cues = 0x1C53BB6B,
        CuePoint = 0xBB,
        CueTime = 0xB3,
        CueTrackPositions = 0xB7,
        CueTrack = 0xF7,
        CueClusterPosition = 0xF1,

        Chapters = 0x1043A770,
        Tags = 0x1254C367,
        Attachments = 0x1941A469,
    }
}
