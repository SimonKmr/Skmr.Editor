using System.Runtime.InteropServices;

namespace Skmr.Editor.Engine.Codecs.Apis.OpenH264
{
    /// <summary>
    /// All functions return 0 on success. Encoder and decoder are C++ objects, their methods are called with
    /// the table of virtual functions, in the order in which codec_api.h declares them.
    /// </summary>
    public static unsafe class Functions
    {
        public const string DllPath = "Dlls/openh264-2.3.1-win64.dll";

        private const int InitializeExtIndex = 1;
        private const int GetDefaultParamsIndex = 2;
        private const int UninitializeIndex = 3;
        private const int EncodeFrameIndex = 4;
        private const int SetOptionIndex = 7;

        private const int TraceLevelOption = 25;

        private const int DecoderInitializeIndex = 0;
        private const int DecoderUninitializeIndex = 1;
        private const int DecodeFrameNoDelayIndex = 3;
        private const int FlushFrameIndex = 5;
        private const int DecoderSetOptionIndex = 8;

        private const int DecoderTraceLevelOption = 9;

        [DllImport(DllPath, CallingConvention = CallingConvention.Cdecl)]
        public static extern int WelsCreateSVCEncoder(out IntPtr encoder);

        [DllImport(DllPath, CallingConvention = CallingConvention.Cdecl)]
        public static extern void WelsDestroySVCEncoder(IntPtr encoder);

        public static int GetDefaultParams(IntPtr encoder, out EncoderParameters parameters)
        {
            fixed (EncoderParameters* pointer = &parameters)
            {
                return ((delegate* unmanaged[Cdecl]<IntPtr, EncoderParameters*, int>)
                    GetMethod(encoder, GetDefaultParamsIndex))(encoder, pointer);
            }
        }

        public static int InitializeExt(IntPtr encoder, in EncoderParameters parameters)
        {
            fixed (EncoderParameters* pointer = &parameters)
            {
                return ((delegate* unmanaged[Cdecl]<IntPtr, EncoderParameters*, int>)
                    GetMethod(encoder, InitializeExtIndex))(encoder, pointer);
            }
        }

        public static int Uninitialize(IntPtr encoder)
        {
            return ((delegate* unmanaged[Cdecl]<IntPtr, int>)GetMethod(encoder, UninitializeIndex))(encoder);
        }

        /// <summary>
        /// The data in <paramref name="info"/> is valid until the next call.
        /// </summary>
        public static int EncodeFrame(IntPtr encoder, in SourcePicture picture, ref FrameInfo info)
        {
            fixed (SourcePicture* picturePointer = &picture)
            fixed (FrameInfo* infoPointer = &info)
            {
                return ((delegate* unmanaged[Cdecl]<IntPtr, SourcePicture*, FrameInfo*, int>)
                    GetMethod(encoder, EncodeFrameIndex))(encoder, picturePointer, infoPointer);
            }
        }

        /// <param name="level">0: nothing, 1: errors, 2: warnings</param>
        public static int SetTraceLevel(IntPtr encoder, int level)
        {
            return ((delegate* unmanaged[Cdecl]<IntPtr, int, void*, int>)
                GetMethod(encoder, SetOptionIndex))(encoder, TraceLevelOption, &level);
        }

        [DllImport(DllPath, CallingConvention = CallingConvention.Cdecl)]
        public static extern int WelsCreateDecoder(out IntPtr decoder);

        [DllImport(DllPath, CallingConvention = CallingConvention.Cdecl)]
        public static extern void WelsDestroyDecoder(IntPtr decoder);

        public static int InitializeDecoder(IntPtr decoder, in DecoderParameters parameters)
        {
            fixed (DecoderParameters* pointer = &parameters)
            {
                return ((delegate* unmanaged[Cdecl]<IntPtr, DecoderParameters*, int>)
                    GetMethod(decoder, DecoderInitializeIndex))(decoder, pointer);
            }
        }

        public static int UninitializeDecoder(IntPtr decoder)
        {
            return ((delegate* unmanaged[Cdecl]<IntPtr, int>)GetMethod(decoder, DecoderUninitializeIndex))(decoder);
        }

        /// <summary>
        /// The planes that <paramref name="info"/> refers to are valid until the next call.
        /// </summary>
        /// <returns>A combination of flags, 0 without errors</returns>
        public static int DecodeFrame(IntPtr decoder, ReadOnlySpan<byte> data, ref DecodedInfo info)
        {
            var planes = stackalloc IntPtr[3];
            fixed (byte* source = data)
            fixed (DecodedInfo* infoPointer = &info)
            {
                return ((delegate* unmanaged[Cdecl]<IntPtr, byte*, int, IntPtr*, DecodedInfo*, int>)
                    GetMethod(decoder, DecodeFrameNoDelayIndex))(decoder, source, data.Length, planes, infoPointer);
            }
        }

        /// <summary>Returns the next picture that is still kept because of the display order.</summary>
        public static int FlushFrame(IntPtr decoder, ref DecodedInfo info)
        {
            var planes = stackalloc IntPtr[3];
            fixed (DecodedInfo* infoPointer = &info)
            {
                return ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr*, DecodedInfo*, int>)
                    GetMethod(decoder, FlushFrameIndex))(decoder, planes, infoPointer);
            }
        }

        /// <param name="level">0: nothing, 1: errors, 2: warnings</param>
        public static int SetDecoderTraceLevel(IntPtr decoder, int level)
        {
            return ((delegate* unmanaged[Cdecl]<IntPtr, int, void*, int>)
                GetMethod(decoder, DecoderSetOptionIndex))(decoder, DecoderTraceLevelOption, &level);
        }

        private static IntPtr GetMethod(IntPtr instance, int index) => (*(IntPtr**)instance)[index];
    }
}
