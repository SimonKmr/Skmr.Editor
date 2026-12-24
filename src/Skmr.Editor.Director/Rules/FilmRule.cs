namespace Skmr.Editor.Director.Rules
{
    /// <summary>A checked "film"</summary>
    /// <param name="MaxLength">null if there is no limit</param>
    internal record FilmRule(TimeSpan? MaxLength)
    {
        /// <summary>
        /// Takes the scenes with the highest score until the film is full. They are never shortened, one that does not fit
        /// is left out and the next one is tried.
        /// </summary>
        public DirectorResult Choose(IReadOnlyList<Scene> scenes)
        {
            if (MaxLength is not { } space) return new DirectorResult(scenes, GetClips(scenes));

            var result = scenes.Select(x => x with { IsInFilm = false }).ToArray();
            IReadOnlyList<TimeRange> clips = [];
            foreach (var i in Enumerable.Range(0, result.Length).OrderByDescending(i => result[i].Score ?? float.NegativeInfinity).ThenBy(i => result[i].Range.Start))
            {
                // What another scene already shows does not need space again
                var range = result[i].Range;
                var needed = range.Duration - new TimeSpan(clips.Sum(x => x.GetOverlap(range).Ticks));
                if (needed > space) continue;

                space -= needed;
                result[i] = result[i] with { IsInFilm = true };
                if (needed > TimeSpan.Zero) clips = GetClips(result);
            }
            return new DirectorResult(result, clips);
        }

        private static IReadOnlyList<TimeRange> GetClips(IEnumerable<Scene> scenes) => TimeRange.Merge(scenes.Where(x => x.IsInFilm).Select(x => x.Range).OrderBy(x => x.Start));
    }
}
