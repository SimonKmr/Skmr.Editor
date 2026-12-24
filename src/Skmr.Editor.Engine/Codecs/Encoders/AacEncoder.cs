using Skmr.Editor.Engine.Bitstreams;
using Skmr.Editor.Engine.Bitstreams.AAC;
using Skmr.Editor.Engine.Codecs.Aac;

namespace Skmr.Editor.Engine.Codecs.Encoders
{
    /// <summary>
    /// Encodes mono and stereo to AAC-LC. Decoded audio starts with <see cref="Delay"/> additional samples.
    /// </summary>
    public class AacEncoder : IAudioEncoder
    {
        //ISO/IEC 14496-3, subpart 4
        private const double SampleScale = 32768;
        private const int MaxBitsPerChannel = 6144;
        private const int MaxOffset = 255;

        // Limits the quality, so that simple signals need less than the target bitrate
        private const int MinOffset = -10;

        // Masking in dB: noise is inaudible this far below the signal. Low and tonal sounds need more distance,
        // the effect decreases with the distance to the frequency of the signal.
        private const double MaskingRatio = 24;
        private const double MaskingRatioPerBark = -0.8;
        private const double TonalMaskingRatio = 14;
        private const double TonalFlatness = -15;
        private const double MaskingSlopeUp = 15;
        private const double MaskingSlopeDown = 30;

        // Energy per coefficient of the rounding noise of 16 bit audio
        private const double SilenceNoise = FilterBank.FrameSize / 3.0;

        // A sudden increase of energy within a block of this size switches to short windows
        private const int AttackBlockSize = 64;
        private const int AttackHistory = 6;
        private const double AttackRatio = 10;

        private readonly FilterBank filterBank = new();
        private readonly double cutoff;
        private readonly int sampleRateIndex;
        private readonly double bitsPerFrame;
        private readonly double maxReservoir;

        // Per channel three blocks: previous, current and next
        private readonly double[][] history;
        private double reservoir;
        private int inputFrames;
        private int outputFrames;
        private bool wasShort;
        private bool isShort;

        public int SampleRate => Config.SampleRate;
        public int Channels => Config.Channels;
        public int FrameSize => FilterBank.FrameSize;

        /// <summary>Samples per channel that a decoder returns before the actual audio</summary>
        public int Delay => FilterBank.FrameSize;

        /// <summary>Target in bits per second</summary>
        public int Bitrate { get; }

        /// <summary>Required by decoders and containers</summary>
        public AudioSpecificConfig Config { get; }

        public bool IsFlushed { get; private set; }

        public AacEncoder(int sampleRate, int channels, int bitrate = 160_000)
        {
            if (channels is not (1 or 2)) throw new NotSupportedException("Only mono and stereo are supported");

            Config = new AudioSpecificConfig(sampleRate, channels);
            sampleRateIndex = Config.SampleRateIndex;

            var maxBitrate = (int)((long)MaxBitsPerChannel * channels * sampleRate / FrameSize);
            ArgumentOutOfRangeException.ThrowIfLessThan(bitrate, 8000 * channels);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(bitrate, maxBitrate);
            Bitrate = bitrate;

            // Low bitrates sound better without the highest frequencies
            cutoff = Math.Min(20_000, 4000 + 0.19 * bitrate / channels);
            bitsPerFrame = (double)bitrate * FrameSize / sampleRate;
            maxReservoir = MaxBitsPerChannel * channels - bitsPerFrame;
            history = Enumerable.Range(0, channels).Select(_ => new double[3 * FrameSize]).ToArray();
        }

        public EncoderState TryEncode(float[]? samples, out byte[]? result)
        {
            result = null;

            if (samples is not null)
            {
                if (IsFlushed) throw new InvalidOperationException("The encoder is already flushed");
                Append(samples);
                inputFrames++;

                // The next frame has to be known to choose the window
                if (inputFrames < 2) return EncoderState.Unknown;
            }
            else
            {
                if (!IsFlushed) return EncoderState.Unknown;

                // The windows overlap, so there is one more frame than blocks of samples
                if (inputFrames == 0 || outputFrames > inputFrames) return EncoderState.Ended;
                Append([]);
            }

            result = EncodeFrame();
            outputFrames++;
            return EncoderState.Success;
        }

        public void Flush()
        {
            IsFlushed = true;
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
        }

        private void Append(float[] samples)
        {
            if (samples.Length % Channels != 0 || samples.Length > FrameSize * Channels)
            {
                throw new ArgumentException($"Expected up to {FrameSize} samples for each channel", nameof(samples));
            }
            if (!samples.All(float.IsFinite))
            {
                throw new ArgumentException("The samples contain invalid numbers", nameof(samples));
            }

            for (int channel = 0; channel < Channels; channel++)
            {
                var blocks = history[channel];
                Array.Copy(blocks, FrameSize, blocks, 0, 2 * FrameSize);
                Array.Clear(blocks, 2 * FrameSize, FrameSize);
                for (int i = 0; i < samples.Length / Channels; i++)
                {
                    blocks[2 * FrameSize + i] = samples[i * Channels + channel] * SampleScale;
                }
            }
        }

        private byte[] EncodeFrame()
        {
            var sequence = ChooseSequence();
            var coefficients = history.Select(x =>
            {
                var result = new double[FrameSize];
                filterBank.Forward(x.AsSpan(0, 2 * FrameSize), result, sequence);
                return result;
            }).ToArray();

            var groups = sequence == WindowSequence.Short ? ChooseGroups(coefficients) : [1];
            var layout = new FrameLayout(sequence, groups, SampleRate, sampleRateIndex, cutoff);

            var spectra = coefficients.Select(layout.Reorder).ToArray();
            var noise = spectra.Select(x => GetAllowedNoise(layout, x)).ToArray();
            var isMidSide = Channels == 2 ? ApplyMidSide(layout, spectra, noise) : [];
            var quantizers = spectra.Select((x, i) => new ChannelQuantizer(layout, x, noise[i])).ToArray();

            // Difficult frames can use bits that previous frames did not need
            var budget = bitsPerFrame + reservoir * (sequence == WindowSequence.Short ? 0.7 : 0.3);
            var writer = FindBestQuality(quantizers, layout, isMidSide, budget);

            var result = writer.ToArray();
            reservoir = Math.Clamp(reservoir + bitsPerFrame - result.Length * 8, 0, maxReservoir);
            return result;
        }

        private BitWriter FindBestQuality(ChannelQuantizer[] quantizers, FrameLayout layout, bool[] isMidSide, double budget)
        {
            // The highest offset removes all coefficients, so there is always a result
            BitWriter? best = null;
            int low = MinOffset, high = MaxOffset;
            while (low <= high)
            {
                var offset = best is null && low == MinOffset && high == MaxOffset ? MinOffset : (low + high) / 2;
                var writer = WriteFrame(quantizers, layout, isMidSide, offset);

                if (writer.Position + 7 <= budget)
                {
                    best = writer;
                    high = offset - 1;
                }
                else
                {
                    low = offset + 1;
                }
            }
            return best ?? WriteFrame(quantizers, layout, isMidSide, MaxOffset);
        }

        private BitWriter WriteFrame(ChannelQuantizer[] quantizers, FrameLayout layout, bool[] isMidSide, int offset)
        {
            const uint singleChannel = 0, channelPair = 1, end = 7;

            foreach (var quantizer in quantizers) quantizer.Quantize(offset);

            var writer = new BitWriter();
            writer.Write(Channels == 2 ? channelPair : singleChannel, 3);
            writer.Write(0, 4);

            if (Channels == 2)
            {
                writer.Write(true); // both channels use the same window
                WriteWindow(writer, layout);
                WriteMidSideMask(writer, isMidSide);
                foreach (var quantizer in quantizers) quantizer.Write(writer, null);
            }
            else
            {
                quantizers[0].Write(writer, x => WriteWindow(x, layout));
            }

            writer.Write(end, 3);
            return writer;
        }

        private static void WriteWindow(BitWriter writer, FrameLayout layout)
        {
            writer.Write(0, 1);
            writer.Write((uint)layout.Sequence, 2);
            writer.Write(0, 1); // sine window

            if (!layout.IsShort)
            {
                writer.Write((uint)layout.BandsPerGroup, 6);
                writer.Write(false); // no prediction
                return;
            }

            writer.Write((uint)layout.BandsPerGroup, 4);
            for (int group = 0; group < layout.Groups.Count; group++)
            {
                // One bit for each window but the first: does it belong to the group of the previous one?
                if (group > 0) writer.Write(false);
                for (int i = 1; i < layout.Groups[group]; i++) writer.Write(true);
            }
        }

        private static void WriteMidSideMask(BitWriter writer, bool[] isMidSide)
        {
            const uint none = 0, perBand = 1, all = 2;

            var type = !isMidSide.Contains(true) ? none : !isMidSide.Contains(false) ? all : perBand;
            writer.Write(type, 2);
            if (type != perBand) return;
            foreach (var value in isMidSide) writer.Write(value);
        }

        // Long windows would spread the noise of a sudden sound to the silence before it
        private WindowSequence ChooseSequence()
        {
            var isNextShort = history.Any(x => HasAttack(x.AsSpan(FrameSize, 2 * FrameSize)));
            var sequence = isShort || (wasShort && isNextShort) ? WindowSequence.Short
                : isNextShort ? WindowSequence.Start
                : wasShort ? WindowSequence.Stop
                : WindowSequence.Long;

            wasShort = sequence == WindowSequence.Short;
            isShort = isNextShort;
            return sequence;
        }

        /// <param name="samples">Two blocks, like the input of the filter bank</param>
        private static bool HasAttack(ReadOnlySpan<double> samples)
        {
            Span<double> energies = stackalloc double[samples.Length / AttackBlockSize];
            for (int i = 2; i < samples.Length; i++)
            {
                // Simple high pass, low tones do not cause audible pre-echos
                var value = samples[i] - 2 * samples[i - 1] + samples[i - 2];
                energies[i / AttackBlockSize] += value * value;
            }

            // Range that is covered by the short windows
            var first = (FilterBank.FrameSize - FilterBank.ShortSize) / 2 / AttackBlockSize;
            var last = samples.Length / AttackBlockSize - first;
            var floor = AttackBlockSize * 100.0;

            for (int i = first; i < last; i++)
            {
                var previous = 0.0;
                for (int j = i - AttackHistory; j < i; j++) previous += energies[j] / AttackHistory;
                if (energies[i] > AttackRatio * Math.Max(previous, floor)) return true;
            }
            return false;
        }

        // Windows with similar energy share their scale factors
        private static List<int> ChooseGroups(double[][] coefficients)
        {
            const double maxRatio = 3;

            var result = new List<int>();
            double min = 0, max = 0;
            for (int window = 0; window < FilterBank.ShortWindows; window++)
            {
                var energy = 1.0;
                foreach (var channel in coefficients)
                {
                    foreach (var x in channel.AsSpan(window * FilterBank.ShortSize, FilterBank.ShortSize)) energy += x * x;
                }

                min = Math.Min(min, energy);
                max = Math.Max(max, energy);
                if (window > 0 && max <= maxRatio * min)
                {
                    result[^1]++;
                }
                else
                {
                    result.Add(1);
                    min = max = energy;
                }
            }
            return result;
        }

        private static double[] GetEnergies(FrameLayout layout, double[] spectrum)
        {
            return layout.Bands.Select(band =>
            {
                var sum = 0.0;
                foreach (var x in spectrum.AsSpan(band.Start, band.Length)) sum += x * x;
                return sum / band.Length;
            }).ToArray();
        }

        private static double[] GetAllowedNoise(FrameLayout layout, double[] spectrum)
        {
            var energies = GetEnergies(layout, spectrum);
            var ratios = layout.Bands.Select(x => GetMaskingRatio(x, spectrum)).ToArray();
            var result = new double[energies.Length];
            var silence = layout.IsShort ? SilenceNoise / FilterBank.ShortWindows : SilenceNoise;

            for (int i = 0; i < result.Length; i++)
            {
                var group = i / layout.BandsPerGroup * layout.BandsPerGroup;
                var masking = 0.0;
                for (int j = group; j < group + layout.BandsPerGroup; j++)
                {
                    var distance = layout.Bands[i].Bark - layout.Bands[j].Bark;
                    var attenuation = distance >= 0 ? distance * MaskingSlopeUp : -distance * MaskingSlopeDown;
                    masking = Math.Max(masking, energies[j] * Math.Pow(10, -(attenuation + ratios[j]) / 10));
                }
                result[i] = Math.Max(masking, silence);
            }
            return result;
        }

        private static double GetMaskingRatio(FrameLayout.Band band, double[] spectrum)
        {
            // The geometric mean is far below the arithmetic mean if a few tones contain the energy
            double sum = 0, logarithms = 0;
            foreach (var x in spectrum.AsSpan(band.Start, band.Length))
            {
                sum += x * x + 1;
                logarithms += Math.Log10(x * x + 1);
            }
            var flatness = 10 * (logarithms / band.Length - Math.Log10(sum / band.Length));
            var tonality = Math.Clamp(flatness / TonalFlatness, 0, 1);

            return MaskingRatio + MaskingRatioPerBark * band.Bark + TonalMaskingRatio * tonality;
        }

        // Stores sum and difference of the channels where that needs fewer bits
        private static bool[] ApplyMidSide(FrameLayout layout, double[][] spectra, double[][] noise)
        {
            var (left, right) = (spectra[0], spectra[1]);
            var mid = left.Zip(right, (l, r) => (l + r) / 2).ToArray();
            var side = left.Zip(right, (l, r) => (l - r) / 2).ToArray();

            var leftEnergy = GetEnergies(layout, left);
            var rightEnergy = GetEnergies(layout, right);
            var midEnergy = GetEnergies(layout, mid);
            var sideEnergy = GetEnergies(layout, side);

            var result = new bool[layout.Bands.Length];
            for (int i = 0; i < result.Length; i++)
            {
                // The noise of both ends up in each channel
                var commonNoise = Math.Min(noise[0][i], noise[1][i]) / 2;
                var stereoCost = (1 + leftEnergy[i] / noise[0][i]) * (1 + rightEnergy[i] / noise[1][i]);
                var midSideCost = (1 + midEnergy[i] / commonNoise) * (1 + sideEnergy[i] / commonNoise);
                if (midSideCost >= stereoCost) continue;

                result[i] = true;
                noise[0][i] = noise[1][i] = commonNoise;
                var band = layout.Bands[i];
                Array.Copy(mid, band.Start, left, band.Start, band.Length);
                Array.Copy(side, band.Start, right, band.Start, band.Length);
            }
            return result;
        }
    }
}
