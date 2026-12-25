using Skmr.Editor.Engine.Codecs.Decoders;
using System.Runtime.InteropServices;

namespace Skmr.Editor.Engine.Codecs.Apis.Codex
{
    internal static unsafe class EncoderFunctions
    {
        /// <returns>Zero if something is not supported</returns>
        [DllImport(Functions.DllPath, EntryPoint = "codex_encoder_create", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Create(CodexCodec codec, uint width, uint height, double frameRate, uint bitrate, uint keyFrameInterval, uint threads);

        [DllImport(Functions.DllPath, EntryPoint = "codex_encoder_encode", CallingConvention = CallingConvention.Cdecl)]
        public static extern CodexStatus Encode(IntPtr encoder, byte* data, long timestamp);

        /// <returns>0 if there is no packet</returns>
        [DllImport(Functions.DllPath, EntryPoint = "codex_encoder_next", CallingConvention = CallingConvention.Cdecl)]
        public static extern int Next(IntPtr encoder, out EncodedPacket packet);

        [DllImport(Functions.DllPath, EntryPoint = "codex_encoder_destroy", CallingConvention = CallingConvention.Cdecl)]
        public static extern void Destroy(IntPtr encoder);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EncodedPacket
    {
        public IntPtr data;
        public nuint length;
        public long timestamp;
        public int isKeyFrame;
    }
}
