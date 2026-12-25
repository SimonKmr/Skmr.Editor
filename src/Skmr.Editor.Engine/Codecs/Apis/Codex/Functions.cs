using Skmr.Editor.Engine.Codecs.Decoders;
using System.Runtime.InteropServices;

namespace Skmr.Editor.Engine.Codecs.Apis.Codex
{
    /// <summary>The library in the folder Codex of this repository</summary>
    internal static unsafe class Functions
    {
        // With the extension of the system, Dlls/codex.so on Linux
        private const string DllPath = "Dlls/codex";

        /// <returns>Zero if the configuration is invalid or not supported</returns>
        [DllImport(DllPath, EntryPoint = "codex_create", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Create(CodexCodec codec, byte* configuration, nuint length, uint threads);

        [DllImport(DllPath, EntryPoint = "codex_decode", CallingConvention = CallingConvention.Cdecl)]
        public static extern DecodingStatus Decode(IntPtr decoder, byte* data, nuint length, long timestamp);

        [DllImport(DllPath, EntryPoint = "codex_flush", CallingConvention = CallingConvention.Cdecl)]
        public static extern DecodingStatus Flush(IntPtr decoder);

        /// <returns>0 if there is no picture</returns>
        [DllImport(DllPath, EntryPoint = "codex_next", CallingConvention = CallingConvention.Cdecl)]
        public static extern int Next(IntPtr decoder, out Picture picture);

        [DllImport(DllPath, EntryPoint = "codex_destroy", CallingConvention = CallingConvention.Cdecl)]
        public static extern void Destroy(IntPtr decoder);
    }

    internal enum DecodingStatus { Success, Invalid, Unsupported }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Picture
    {
        public IntPtr planeY, planeU, planeV;

        /// <summary>In samples with 16 bits</summary>
        public int strideY, strideU, strideV;
        public int width, height, bitDepth;
        public int chromaShiftX, chromaShiftY;

        /// <summary>Numbers of ITU-T H.273</summary>
        public int primaries, transfer, matrix;
        public int isFullRange;
        public long timestamp;
    }
}
