using System;
using System.Collections.Generic;
using System.Numerics;

namespace Skmr.Editor.UI.Components.Timeline
{
    /// <summary>
    /// Summarizes any part of a long row of values without reading all of them, like the zoom levels of a map.
    /// Every level combines four values of the previous one.
    /// </summary>
    /// <param name="length">How many values there can be</param>
    /// <param name="read">One value, only called for known ones</param>
    /// <param name="combine">The order of the values does not matter</param>
    public class ZoomLevels<T>(int length, Func<int, T> read, Func<T, T, T> combine) where T : struct
    {
        private const int Factor = 4;

        // The values themselves are not part of it
        private readonly T[][] levels = CreateLevels(length);
        private volatile int known;

        /// <summary>How many values are known</summary>
        public int Known => known;

        private static T[][] CreateLevels(int length)
        {
            var levels = new List<T[]>();
            while ((length /= Factor) > 0) levels.Add(new T[length]);
            return [.. levels];
        }

        /// <summary>More values can be read now. The other ones can be used by another thread meanwhile.</summary>
        /// <param name="count">All known values, from the beginning</param>
        public void Extend(int count)
        {
            var (first, end) = (known, count);
            for (int level = 0; level < levels.Length; level++)
            {
                // Only complete ones
                (first, end) = (first / Factor, end / Factor);
                for (int i = first; i < end; i++)
                {
                    var result = Read(level, i * Factor);
                    for (int j = 1; j < Factor; j++) result = combine(result, Read(level, i * Factor + j));
                    levels[level][i] = result;
                }
            }
            known = count;
        }

        private T Read(int level, int index) => level == 0 ? read(index) : levels[level - 1][index];

        /// <returns>null if none of the values is known</returns>
        public T? Get(int first, int end)
        {
            (first, end) = (Math.Max(0, first), Math.Min(known, end));
            T? result = null;
            void Add(int level, int index) => result = result is T value ? combine(value, Read(level, index)) : Read(level, index);

            // What does not fill a value of the next level at both ends, then the same there
            for (int level = 0; first < end; level++)
            {
                var isLast = level == levels.Length;
                while (first < end && (isLast || first % Factor != 0)) Add(level, first++);
                while (first < end && end % Factor != 0) Add(level, --end);
                (first, end) = (first / Factor, end / Factor);
            }
            return result;
        }

        /// <summary>
        /// How many values are drawn together. It only changes with the zoom, and beginning at a multiple of it makes sure
        /// that the picture stays the same while it is scrolled.
        /// </summary>
        /// <param name="valuesPerPixel">Can be less than 1</param>
        /// <returns>A power of two that needs at least one pixel</returns>
        public static int GetStep(double valuesPerPixel) => valuesPerPixel <= 1 ? 1 : (int)BitOperations.RoundUpToPowerOf2((uint)Math.Ceiling(Math.Min(valuesPerPixel, 1 << 29)));
    }
}
