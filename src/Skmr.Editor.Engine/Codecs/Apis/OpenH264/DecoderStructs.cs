using System.Runtime.InteropServices;

namespace Skmr.Editor.Engine.Codecs.Apis.OpenH264
{
    /// <summary>SDecodingParam</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DecoderParameters
    {
        public const byte AllLayers = 255;
        public const int Avc = 0;

        public IntPtr reconstructionFileName;
        public uint cpuLoad;
        public byte targetLayer;
        public int errorConcealment;
        public byte parseOnly;
        public uint videoPropertySize;
        public int bitstreamType;
    }

    /// <summary>SBufferInfo</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DecodedInfo
    {
        /// <summary>1 if there is a picture</summary>
        public int status;
        public ulong inputTimestamp;
        public ulong outputTimestamp;
        public int width;
        public int height;
        public int format;
        public int strideY;
        public int strideUV;
        public IntPtr planeY;
        public IntPtr planeU;
        public IntPtr planeV;
    }
}
