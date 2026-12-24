using System.Runtime.InteropServices;

namespace Skmr.Editor.Engine.Codecs.Apis.OpenH264
{
    /// <summary>
    /// All functions return 0 on success. The encoder is a C++ object, its methods are called with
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

        private static IntPtr GetMethod(IntPtr instance, int index) => (*(IntPtr**)instance)[index];
    }
}
