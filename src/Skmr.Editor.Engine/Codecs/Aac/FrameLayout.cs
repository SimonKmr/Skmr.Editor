namespace Skmr.Editor.Engine.Codecs.Aac
{
    /// <summary>
    /// Order of the coefficients while encoding. The windows of a group are interleaved band by band,
    /// so that every band is one continuous range, no matter which windows are used.
    /// </summary>
    internal class FrameLayout
    {
        public readonly record struct Band(int Start, int Length, double Bark);

        private readonly int[] order = new int[FilterBank.FrameSize];

        public WindowSequence Sequence { get; }
        public IReadOnlyList<int> Groups { get; }
        public int BandsPerGroup { get; }

        /// <summary>Bands of all groups one after another</summary>
        public Band[] Bands { get; }

        public bool IsShort => Sequence == WindowSequence.Short;

        /// <param name="groups">Number of windows in each group</param>
        /// <param name="cutoff">Higher frequencies are not coded</param>
        public FrameLayout(WindowSequence sequence, IReadOnlyList<int> groups, int sampleRate, int sampleRateIndex, double cutoff)
        {
            Sequence = sequence;
            Groups = groups;

            var offsets = (IsShort ? AacTables.ShortBandOffsets : AacTables.LongBandOffsets)[sampleRateIndex];
            var bandwidth = sampleRate / 2.0 / (IsShort ? FilterBank.ShortSize : FilterBank.FrameSize);
            BandsPerGroup = offsets.Take(offsets.Length - 1).Count(x => x * bandwidth < cutoff);
            Bands = new Band[groups.Count * BandsPerGroup];

            int position = 0, firstWindow = 0;
            for (int group = 0; group < groups.Count; group++)
            {
                for (int band = 0; band < BandsPerGroup; band++)
                {
                    var start = position;
                    for (int window = firstWindow; window < firstWindow + groups[group]; window++)
                    {
                        for (int i = offsets[band]; i < offsets[band + 1]; i++)
                        {
                            order[position++] = window * FilterBank.ShortSize + i;
                        }
                    }

                    var center = (offsets[band] + offsets[band + 1]) / 2.0 * bandwidth;
                    Bands[group * BandsPerGroup + band] = new Band(start, position - start, ToBark(center));
                }
                firstWindow += groups[group];
            }
            CodedLength = position;
        }

        public int CodedLength { get; }

        public double[] Reorder(double[] coefficients)
        {
            var result = new double[CodedLength];
            for (int i = 0; i < result.Length; i++) result[i] = coefficients[order[i]];
            return result;
        }

        private static double ToBark(double frequency)
        {
            return 13 * Math.Atan(0.00076 * frequency) + 3.5 * Math.Atan(Math.Pow(frequency / 7500, 2));
        }
    }
}
