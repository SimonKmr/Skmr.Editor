using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.Engine.Codecs.Apis.Rav1e;
using System.Runtime.InteropServices;

namespace Skmr.Editor.Engine.Codecs.Encoders
{
    public class Rav1e : IVideoEncoder, IDisposable
    {
        private const string FastestSpeed = "10";
        private const int MaximumTiles = 16;
        private const int MinimumSize = 16;

        private IntPtr context;
        private IntPtr config;
        private bool isDisposed = false;

        public int Width { get; }
        public int Height { get; }
        public int Fps { get; }
        public bool IsFlushed { get; private set; }

        public Rav1e(int width, int height, int fps = 30)
        {
            //rav1e does not create an encoder for them
            if (width < MinimumSize) throw new ArgumentOutOfRangeException(nameof(width), width, $"Has to be at least {MinimumSize}");
            if (height < MinimumSize) throw new ArgumentOutOfRangeException(nameof(height), height, $"Has to be at least {MinimumSize}");

            this.Width = width;
            this.Height = height;
            this.Fps = fps;

            //Create a config file and set width and height
            config = Functions.rav1e_config_default();
            var statusCodeConfigParseWidth = Functions.rav1e_config_parse(config, "width", width.ToString()); //1920
            var statusCodeConfigParseHeight = Functions.rav1e_config_parse(config, "height", height.ToString()); //1080

            if (statusCodeConfigParseWidth != 0)
            {
                throw new Exception("Error while parsing width");
            }

            if (statusCodeConfigParseHeight != 0)
            {
                throw new Exception("Error while parsing height");
            }

            //Set Framerate
            var time_base = new Rational() { num = 1, den = Convert.ToUInt64(fps) };
            var statusCodeConfigParseTimingInfo = Functions.rav1e_config_parse(config, "enable_timing_info", "true"); //true

            if (statusCodeConfigParseTimingInfo != 0)
            {
                throw new Exception("Error while parsing enable_timing_info");
            }

            Functions.rav1e_config_set_time_base(config, time_base);

            //Describes the output of ToYCbCr, otherwise players assume limited range and show wrong colors
            var statusCodePixelFormat = Functions.rav1e_config_set_pixel_format(
                config, 8, ChromaSampling.Cs420, ChromaSamplePosition.Unknown, PixelRange.Full);

            if (statusCodePixelFormat != 0)
            {
                throw new Exception("Error while setting the pixel format");
            }

            var statusCodeColorDescription = Functions.rav1e_config_set_color_description(
                config, MatrixCoefficients.BT601, ColorPrimaries.BT709, TransferCharacteristics.SRGB);

            if (statusCodeColorDescription != 0)
            {
                throw new Exception("Error while setting the color description");
            }

            //Everything else takes too long for a whole video. Without tiles, only one core is used most of the time
            if (Functions.rav1e_config_parse(config, "speed", FastestSpeed) != 0 ||
                Functions.rav1e_config_parse(config, "tiles", Math.Min(Environment.ProcessorCount, MaximumTiles).ToString()) != 0)
            {
                throw new Exception("Error while setting the speed");
            }

            //Creates a context out of the config
            context = Functions.rav1e_context_new(config);
            if (context == IntPtr.Zero)
            {
                Functions.rav1e_config_unref(config);
                throw new NotSupportedException($"AV1 can not be encoded with {width}x{height} and {fps} fps");
            }
        }

        private EncoderState SendFrame(Frame<RGB> input)
        {
            var ycbcr = input.ToY4MFrame();
            var status = SendFrame(ycbcr);
            return ToState(status);
        }

        private EncoderStatus SendFrame(Y4M.Y4MFrame ycbcr)
        {

            //Creates a frame
            var frame = Functions.rav1e_frame_new(context);
            var y = ycbcr.Get(Y4M.Y4MChannel.Y);
            var cb = ycbcr.Get(Y4M.Y4MChannel.Cb);
            var cr = ycbcr.Get(Y4M.Y4MChannel.Cr);

            //Create references of frame data
            GCHandle arr1 = GCHandle.Alloc(y, GCHandleType.Pinned);
            GCHandle arr2 = GCHandle.Alloc(cb, GCHandleType.Pinned);
            GCHandle arr3 = GCHandle.Alloc(cr, GCHandleType.Pinned);

            //move frame data into encoder frame
            //Stride => count of bytes till next line
            Functions.rav1e_frame_fill_plane(frame, 0, arr1.AddrOfPinnedObject(), new IntPtr(y.Length), new IntPtr(Width), 1);
            Functions.rav1e_frame_fill_plane(frame, 1, arr2.AddrOfPinnedObject(), new IntPtr(cb.Length), new IntPtr(ycbcr.ChromaWidth), 1);
            Functions.rav1e_frame_fill_plane(frame, 2, arr3.AddrOfPinnedObject(), new IntPtr(cr.Length), new IntPtr(ycbcr.ChromaWidth), 1);

            //Appends Frame on queue
            var status = Functions.rav1e_send_frame(context, frame);
            Functions.rav1e_frame_unref(frame);
            //Free arrays 
            arr1.Free();
            arr2.Free();
            arr3.Free();

            return status;
        }

        private EncoderState ReceiveFrame(out byte[]? data)
        {
            while (true)
            {
                data = null;

                //Request Packet
                IntPtr ptr = IntPtr.Zero;
                EncoderStatus status;

                //Wait till Frame is encoded
                do
                {
                    status = Functions.rav1e_receive_packet(context, ref ptr);
                    Thread.Yield();
                } while (status == EncoderStatus.Encoded);

                //Check if Packet is usable
                if (status.Equals(EncoderStatus.LimitReached)) return ToState(status);

                //If Decoding was successful
                if (status == EncoderStatus.Success)
                {
                    //Save Packet to Array
                    var pktRes = Marshal.PtrToStructure<Packet>(ptr);
                    data = new byte[(int)pktRes.len];
                    Marshal.Copy(pktRes.data, data, 0, data.Length);

                    //Allow Packet to be removed from Memory
                    Functions.rav1e_packet_unref(ptr);

                    //Send Frame
                    return ToState(status);
                }
                else
                {
                    return ToState(status);
                }
            }
        }

        public void Flush()
        {
            Functions.rav1e_send_frame(context, IntPtr.Zero);
            this.IsFlushed = true;
        }

        public void Dispose()
        {
            if (this.isDisposed)
            {
                return;
            }
            this.isDisposed = true;

            Functions.rav1e_config_unref(config);
            Functions.rav1e_context_unref(context);
            GC.SuppressFinalize(this);
        }

        private static EncoderState ToState(EncoderStatus status)
        {
            switch (status)
            {
                case EncoderStatus.Failure:
                    return EncoderState.Failure;
                case EncoderStatus.LimitReached:
                    return EncoderState.Ended;
                case EncoderStatus.Success:
                    return EncoderState.Success;
                default:
                    return EncoderState.Unknown;
            }
        }

        public EncoderState TryEncode(Frame<RGB>? frame, out byte[]? result)
        {
            if (!IsFlushed && frame is not null)
            {
                var sendStatus = this.SendFrame(frame);
                if (sendStatus != EncoderState.Success)
                {
                    result = null;
                    return sendStatus;
                }
            }

            var receiveFrameStatus = this.ReceiveFrame(out byte[]? data);
            result = null;

            if (receiveFrameStatus == EncoderState.Success && data != null)
            {
                result = data;
            }

            return receiveFrameStatus;
        }
    }
}
