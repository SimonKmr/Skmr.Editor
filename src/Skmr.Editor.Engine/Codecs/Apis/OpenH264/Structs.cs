using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Skmr.Editor.Engine.Codecs.Apis.OpenH264
{
    // Must match codec_app_def.h of OpenH264 2.3.1 exactly. Bools of C++ are bytes here.

    public enum UsageType
    {
        // The header also lists non real time types, but the encoder rejects them
        CameraVideo,
        ScreenContent,
    }

    public enum RateControlMode
    {
        Off = -1,
        Quality = 0,
        Bitrate = 1,
        BufferBased = 2,
    }

    public enum ComplexityMode
    {
        Low,
        Medium,
        High,
    }

    public enum Profile
    {
        Unknown = 0,
        Baseline = 66,
        Main = 77,
        High = 100,
    }

    public enum FrameType
    {
        Invalid,
        /// Key frame.
        Idr,
        I,
        P,
        /// Frame was dropped by the rate control.
        Skip,
        IPMixed,
    }

    /// <summary>SEncParamExt</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct EncoderParameters
    {
        public const int MaxSpatialLayers = 4;

        public UsageType usageType;
        public int width;
        public int height;
        /// Bits per second.
        public int targetBitrate;
        public RateControlMode rateControlMode;
        public float maxFrameRate;

        public int temporalLayerCount;
        public int spatialLayerCount;
        public SpatialLayers spatialLayers;

        public ComplexityMode complexityMode;
        /// Frames between two key frames.
        public uint intraPeriod;
        public int referenceFrameCount;
        /// 0: SPS and PPS always use the same ID.
        public int parameterSetStrategy;
        public byte prefixNalAdding;
        public byte enableSsei;
        public byte simulcastAvc;
        public int paddingFlag;
        /// 0: CAVLC, 1: CABAC.
        public int entropyCodingMode;

        public byte enableFrameSkip;
        public int maxBitrate;
        public int maxQp;
        public int minQp;
        public uint maxNalSize;

        public byte enableLongTermReference;
        public int longTermReferenceCount;
        public uint longTermReferenceMarkPeriod;

        /// 0: automatic, 1: one thread.
        public ushort threadCount;
        public byte useLoadBalancing;

        public int loopFilterDisable;
        public int loopFilterAlphaOffset;
        public int loopFilterBetaOffset;

        public byte enableDenoise;
        public byte enableBackgroundDetection;
        public byte enableAdaptiveQuant;
        public byte enableFrameCropping;
        public byte enableSceneChangeDetect;
        public byte isLosslessLink;
        public byte fixRateControlOvershoot;
        public int idrBitrateRatio;
    }

    [InlineArray(EncoderParameters.MaxSpatialLayers)]
    public struct SpatialLayers
    {
        private SpatialLayer first;
    }

    /// <summary>SSpatialLayerConfig</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SpatialLayer
    {
        public int width;
        public int height;
        public float frameRate;
        public int bitrate;
        public int maxBitrate;
        public Profile profile;
        /// 0: automatic.
        public int level;
        public int qp;
        public SliceArgument sliceArgument;

        public byte hasVideoSignalType;
        /// 5: not specified.
        public byte videoFormat;
        public byte isFullRange;
        public byte hasColorDescription;
        // The values are defined by ITU-T H.273
        public byte colorPrimaries;
        public byte transferCharacteristics;
        public byte matrixCoefficients;

        public byte hasAspectRatio;
        public int aspectRatio;
        public ushort aspectRatioWidth;
        public ushort aspectRatioHeight;
    }

    /// <summary>SSliceArgument</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SliceArgument
    {
        /// 0: one slice per frame.
        public int mode;
        public uint count;
        public SliceSizes macroblockCounts;
        public uint sizeConstraint;
    }

    [InlineArray(35)]
    public struct SliceSizes
    {
        private uint first;
    }

    /// <summary>SSourcePicture</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SourcePicture
    {
        /// videoFormatI420
        public const int I420 = 23;

        public int colorFormat;
        public PlaneStrides strides;
        public PlanePointers planes;
        public int width;
        public int height;
        /// Milliseconds.
        public long timestamp;
    }

    [InlineArray(4)]
    public struct PlaneStrides
    {
        private int first;
    }

    [InlineArray(4)]
    public struct PlanePointers
    {
        private IntPtr first;
    }

    /// <summary>SFrameBSInfo</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FrameInfo
    {
        public int layerCount;
        public LayerInfos layers;
        public FrameType frameType;
        public int size;
        public long timestamp;
    }

    [InlineArray(128)]
    public struct LayerInfos
    {
        private LayerInfo first;
    }

    /// <summary>SLayerBSInfo</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct LayerInfo
    {
        public byte temporalId;
        public byte spatialId;
        public byte qualityId;
        public FrameType frameType;
        public byte layerType;
        public int subSequenceId;
        public int nalCount;
        /// Array with the length of each NAL unit, including its start code.
        public IntPtr nalLengths;
        /// The NAL units one after another.
        public IntPtr data;
    }
}
