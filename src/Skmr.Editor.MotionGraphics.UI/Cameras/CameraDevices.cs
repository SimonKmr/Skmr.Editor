using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace Skmr.Editor.MotionGraphics.UI.Cameras
{
    /// <summary>Asks DirectShow for the names of the cameras. OpenCV uses the same order, but only knows their numbers.</summary>
    [SupportedOSPlatform("windows")]
    internal static class CameraDevices
    {
        private static readonly Guid deviceEnumerator = new("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
        private static readonly Guid videoInputs = new("860BB310-5D01-11D0-BD3B-00A0C911CE86");

        /// <summary>Their position is the number of the camera. The same ones get a number.</summary>
        public static List<string> GetNames()
        {
            var result = new List<string>();
            object? creator = null;
            IEnumMoniker? monikers = null;
            try
            {
                creator = Activator.CreateInstance(Type.GetTypeFromCLSID(deviceEnumerator, throwOnError: true)!);
                var category = videoInputs;
                // Without a camera there is no list
                if (((ICreateDevEnum)creator!).CreateClassEnumerator(ref category, out monikers, 0) != 0 || monikers is null) return result;

                var next = new IMoniker[1];
                while (monikers.Next(1, next, IntPtr.Zero) == 0)
                {
                    var name = ReadName(next[0]) ?? "Webcam";
                    Marshal.ReleaseComObject(next[0]);
                    var unique = name;
                    for (int number = 2; result.Contains(unique); number++) unique = $"{name} ({number})";
                    result.Add(unique);
                }
            }
            catch (Exception)
            {
                // Depends on the driver, .NET has another exception for many of its errors.
                // The ones that were found until now can be used
            }
            finally
            {
                if (monikers is not null) Marshal.ReleaseComObject(monikers);
                if (creator is not null) Marshal.ReleaseComObject(creator);
            }
            return result;
        }

        private static string? ReadName(IMoniker moniker)
        {
            object? properties = null;
            try
            {
                var type = typeof(IPropertyBag).GUID;
                moniker.BindToStorage(null!, null, ref type, out properties);
                object? value = null;
                return ((IPropertyBag)properties).Read("FriendlyName", ref value, IntPtr.Zero) == 0 ? value as string : null;
            }
            catch (Exception)
            {
                // It still counts, otherwise the numbers of the other ones would be wrong
                return null;
            }
            finally
            {
                if (properties is not null) Marshal.ReleaseComObject(properties);
            }
        }

        [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICreateDevEnum
        {
            [PreserveSig]
            int CreateClassEnumerator(ref Guid type, out IEnumMoniker? monikers, int flags);
        }

        [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyBag
        {
            [PreserveSig]
            int Read([MarshalAs(UnmanagedType.LPWStr)] string name, [In, Out, MarshalAs(UnmanagedType.Struct)] ref object? value, IntPtr errorLog);

            [PreserveSig]
            int Write([MarshalAs(UnmanagedType.LPWStr)] string name, [In, MarshalAs(UnmanagedType.Struct)] ref object value);
        }
    }
}
