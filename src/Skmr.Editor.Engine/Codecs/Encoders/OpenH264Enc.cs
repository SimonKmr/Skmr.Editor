using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.Engine.Codecs.Apis.OpenH264;
using Skmr.Editor.Engine.Y4M;
using System.Runtime.InteropServices;

namespace Skmr.Editor.Engine.Codecs.Encoders
{
    /// <summary>
    /// Encodes H.264 with start codes (Annex B), which H264Format stores in MP4 and Matroska.
    /// Requires a 64 bit process.
    /// </summary>
    public class OpenH264Enc : IVideoEncoder
    {
        private const double DefaultBitsPerPixel = 0.1;
        private const int KeyFrameSeconds = 2;

        // ITU-T H.273, describes the output of ToYCbCr
        private const byte UnspecifiedVideoFormat = 5;
        private const byte Bt709Primaries = 1;
        private const byte SrgbTransfer = 13;
        private const byte Bt601Matrix = 6;

        private readonly IntPtr encoder;
        private FrameInfo info;
        private long frameNumber;
        private bool isDisposed;

        public int Width { get; }
        public int Height { get; }
        public float Fps { get; }

        /// <summary>Target in bits per second</summary>
        public int Bitrate { get; }

        public bool IsFlushed { get; private set; }

        /// <param name="bitrate">Target in bits per second, null to choose it by resolution and frame rate</param>
        public OpenH264Enc(int width, int height, float fps = 30, int? bitrate = null)
        {
            // H.264 with 4:2:0 stores the colors of 2x2 pixels together
            if (width < 16 || width % 2 != 0) throw new ArgumentOutOfRangeException(nameof(width), width, "Has to be even and at least 16");
            if (height < 16 || height % 2 != 0) throw new ArgumentOutOfRangeException(nameof(height), height, "Has to be even and at least 16");
            if (!(fps > 0 && float.IsFinite(fps))) throw new ArgumentOutOfRangeException(nameof(fps));
            if (bitrate <= 0) throw new ArgumentOutOfRangeException(nameof(bitrate));

            Width = width;
            Height = height;
            Fps = fps;
            Bitrate = bitrate ?? (int)Math.Min(int.MaxValue, width * (double)height * fps * DefaultBitsPerPixel);

            if (Functions.WelsCreateSVCEncoder(out encoder) != 0 || encoder == IntPtr.Zero)
            {
                throw new InvalidOperationException("The OpenH264 encoder could not be created");
            }

            try
            {
                Initialize();
            }
            catch
            {
                Functions.WelsDestroySVCEncoder(encoder);
                throw;
            }
        }

        private void Initialize()
        {
            // Hides the warning that the bitrate can be exceeded because no frames are dropped
            ThrowIfFailed(Functions.SetTraceLevel(encoder, 1), "setting the trace level");
            ThrowIfFailed(Functions.GetDefaultParams(encoder, out var parameters), "reading the default parameters");

            parameters.usageType = UsageType.CameraVideo;
            parameters.width = Width;
            parameters.height = Height;
            parameters.maxFrameRate = Fps;
            parameters.targetBitrate = Bitrate;
            parameters.rateControlMode = RateControlMode.Bitrate;
            parameters.complexityMode = ComplexityMode.High;
            parameters.intraPeriod = (uint)Math.Max(1, Math.Round(Fps * KeyFrameSeconds));
            parameters.parameterSetStrategy = 0;
            parameters.entropyCodingMode = 1;
            parameters.enableFrameSkip = 0; // every frame needs a result

            parameters.spatialLayerCount = 1;
            ref var layer = ref parameters.spatialLayers[0];
            layer.width = Width;
            layer.height = Height;
            layer.frameRate = Fps;
            layer.bitrate = Bitrate;
            layer.profile = Profile.High;
            layer.hasVideoSignalType = 1;
            layer.videoFormat = UnspecifiedVideoFormat;
            layer.isFullRange = 1;
            layer.hasColorDescription = 1;
            layer.colorPrimaries = Bt709Primaries;
            layer.transferCharacteristics = SrgbTransfer;
            layer.matrixCoefficients = Bt601Matrix;

            ThrowIfFailed(Functions.InitializeExt(encoder, parameters), "initializing the encoder");
        }

        public EncoderState TryEncode(Frame<RGB>? image, out byte[]? result)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            result = null;

            // Every frame is returned immediately, so nothing remains after the last one
            if (image is null) return IsFlushed ? EncoderState.Ended : EncoderState.Unknown;
            if (IsFlushed) throw new InvalidOperationException("The encoder is already flushed");

            if (image.Width != Width || image.Height != Height)
            {
                throw new ArgumentException($"Expected a frame with {Width}x{Height} pixels", nameof(image));
            }

            var data = image.ToY4MFrame().GetData();
            var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                var picture = CreatePicture(handle.AddrOfPinnedObject());
                if (Functions.EncodeFrame(encoder, picture, ref info) != 0) return EncoderState.Failure;
            }
            finally
            {
                handle.Free();
            }
            frameNumber++;

            if (info.frameType is FrameType.Invalid or FrameType.Skip) return EncoderState.Failure;

            result = ReadLayers();
            return EncoderState.Success;
        }

        public void Flush()
        {
            IsFlushed = true;
        }

        public void Dispose()
        {
            if (isDisposed) return;
            isDisposed = true;

            Functions.Uninitialize(encoder);
            Functions.WelsDestroySVCEncoder(encoder);
            GC.SuppressFinalize(this);
        }

        private SourcePicture CreatePicture(IntPtr data)
        {
            var picture = new SourcePicture
            {
                colorFormat = SourcePicture.I420,
                width = Width,
                height = Height,
                timestamp = (long)(frameNumber * 1000 / (double)Fps),
            };
            picture.strides[0] = Width;
            picture.strides[1] = picture.strides[2] = Width / 2;
            picture.planes[0] = data;
            picture.planes[1] = data + Width * Height;
            picture.planes[2] = data + Width * Height * 5 / 4;
            return picture;
        }

        // The parameter sets and the picture are separate layers
        private byte[] ReadLayers()
        {
            var result = new MemoryStream();
            for (int i = 0; i < info.layerCount; i++)
            {
                var layer = info.layers[i];
                var size = 0;
                for (int j = 0; j < layer.nalCount; j++) size += Marshal.ReadInt32(layer.nalLengths, j * sizeof(int));

                var data = new byte[size];
                Marshal.Copy(layer.data, data, 0, size);
                result.Write(data);
            }
            return result.ToArray();
        }

        private static void ThrowIfFailed(int status, string action)
        {
            if (status != 0) throw new InvalidOperationException($"OpenH264 failed with status {status} while {action}");
        }
    }
}
