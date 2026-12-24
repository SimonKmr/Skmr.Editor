using Skmr.Editor.Data.Colors;
using Skmr.Editor.Data.Interfaces;
using Skmr.Editor.Engine.Codecs;

namespace Skmr.Editor.Engine.Renderer
{
    public class Renderer(IRenderable<RGB> sequence, IVideoEncoder encoder)
    {
        public IRenderable<RGB> Sequence { get; private set; } = sequence;
        public IVideoEncoder Encoder { get; private set; } = encoder;
        public int StartFrame { get; set; }
        public int EndFrame { get; set; }
        public int MaxThreads { get; private set; } = 4;
        public Action<int, byte[]> FrameRendered { get; set; } = delegate { };

        // Encoders buffer frames, so a packet usually belongs to an earlier frame than
        // the one that was just sent. Packets arrive in display order and are counted here.
        private int nextOutputFrame;

        public void Render()
        {
            nextOutputFrame = StartFrame;

            for (int i = StartFrame; i < EndFrame; i++)
            {
                RenderFrame(i);
            }

            Encoder.Flush();

            // Receive the frames that are still buffered in the encoder
            while (true)
            {
                var state = Encoder.TryEncode(null, out var result);

                if (state == EncoderState.Ended)
                {
                    break;
                }

                if (state != EncoderState.Success || result is null)
                {
                    throw new InvalidOperationException($"Encoder returned {state} while receiving the remaining frames");
                }

                EmitFrame(result);
            }
        }

        public byte[]? RenderFrame(int frame)
        {
            var currentFrame = Sequence.GetFrame(frame);
            var state = Encoder.TryEncode(currentFrame, out var result);

            if (state == EncoderState.Failure)
            {
                throw new InvalidOperationException($"Encoder failed at frame {frame}");
            }

            // No result means that the encoder needs more frames first
            if (result is not null)
            {
                EmitFrame(result);
            }

            return result;
        }

        private void EmitFrame(byte[] data)
        {
            FrameRendered(nextOutputFrame, data);
            nextOutputFrame++;
        }
    }
}
