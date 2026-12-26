using Skmr.Editor.App.Models;
using Skmr.Editor.Material.Files;
using Skmr.Editor.MotionGraphics.Elements;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.App.Directing
{
    /// <summary>Everything besides the project that is needed to create a video</summary>
    /// <param name="GetContents">What a column shows during a passage, one after the other. Gaps are filled if it is empty, but not with <see cref="PlanContentKind.Nothing"/>.</param>
    /// <param name="GetLength">Of a video or sound in seconds, null if it can not be used or is not known yet</param>
    /// <param name="Videos">Fill the gaps</param>
    /// <param name="Music">Paths of the sounds, they are played one after the other</param>
    public record DirectorInput(IReadOnlyList<PlanPassage> Passages, Func<PlanPassage, PlanColumn, IReadOnlyList<PlanContent>> GetContents,
        Func<string, double?> GetLength, IReadOnlyList<FootageVideo> Videos, IReadOnlyList<string> Music, bool HasVoice);

    /// <summary>Where a clip comes from</summary>
    /// <param name="Column">null for the sounds</param>
    /// <param name="IsChosen">Otherwise it only fills a gap</param>
    public record PlanPlace(int Passage, PlanColumn? Column, bool IsChosen);

    /// <summary>Creates the video from the plan: the voice decides how long everything is.</summary>
    public class VideoDirector
    {
        // In seconds
        private const double EndLength = 1;
        private const double MusicFade = 2;
        private const double MusicRamp = 0.4;

        // Between two passages with a shorter distance the music stays quiet
        private const double MinimumLoudLength = 2;

        // In percent
        private const double MusicVolume = 45;
        private const double LoweredMusicVolume = 14;

        private readonly Project project;
        private readonly DirectorInput input;
        private readonly PlanSettings settings;
        private readonly Composition video;
        private readonly Dictionary<Layer, PlanPlace> places = [];

        /// <summary>Clips that only show a segment, in seconds of the file</summary>
        private readonly Dictionary<Layer, (double Start, double End)> segments = [];

        /// <summary>First frame of every passage, and the end of the video</summary>
        private readonly int[] borders;

        private VideoDirector(Project project, DirectorInput input)
        {
            (this.project, this.input) = (project, input);
            settings = project.Plan.Settings;
            video = project.Main;

            // The next passage begins after the pause, until then this one is shown
            var time = 0.0;
            var starts = new List<int>();
            foreach (var passage in input.Passages)
            {
                if (starts.Count > 0) time += passage.IsSection ? settings.SectionPause : settings.Pause;
                starts.Add(ToFrames(time));
                time += passage.Length;
            }
            borders = [.. starts, Math.Min(ToFrames(time + EndLength), Project.MaximumLength)];
        }

        /// <summary>Replaces the clips and tracks of the video.</summary>
        /// <returns>Where its clips come from</returns>
        public static IReadOnlyDictionary<Layer, PlanPlace> Create(Project project, DirectorInput input)
        {
            var director = new VideoDirector(project, input);
            director.Create();
            return director.places;
        }

        private int ToFrames(double seconds) => (int)Math.Min(Project.MaximumLength, Math.Round(seconds * project.Fps));

        private double ToSeconds(int frames) => frames / (double)project.Fps;

        private void Create()
        {
            video.Layers.Clear();
            video.Tracks.Clear();
            var columns = project.Plan.Columns;
            foreach (var column in columns)
            {
                var track = new VideoTrack(column.Name, column.Kind == PlanColumnKind.Graphic ? TrackKind.Graphic : TrackKind.Video);
                video.Tracks.Add(track);
                for (int i = 0; i < input.Passages.Count; i++) AddContents(track, column, i);
                // The other ones would hide what is below them
                if (settings.FillsGaps && input.Passages.Count > 0 && column == columns.LastOrDefault(x => x.Kind == PlanColumnKind.Picture)) FillGaps(track, column);
            }
            AddVoice();
            AddMusic();
            project.UpdateClips();
        }

        private Layer Add(VideoTrack track, string type, string name, int start, int end, PlanPlace place)
        {
            var clip = project.CreateLayer(type);
            (clip.Name, clip.Track, clip.Start, clip.End) = (name, track, start, end);
            video.Layers.Add(clip);
            places.Add(clip, place);
            return clip;
        }

        #region Pictures

        private void AddContents(VideoTrack track, PlanColumn column, int passage)
        {
            var contents = input.GetContents(input.Passages[passage], column);
            var start = borders[passage];
            for (int i = 0; i < contents.Count; i++)
            {
                // Each one has to be visible, even if there is not enough time for all of them
                var end = start + (borders[passage + 1] - start) / (contents.Count - i);
                if (Add(track, contents[i], start, end, input.Passages[passage], new(passage, column, true)) is Layer clip) start = clip.End;
            }
        }

        private Layer? Add(VideoTrack track, PlanContent content, int start, int maximumEnd, PlanPassage passage, PlanPlace place)
        {
            if (maximumEnd <= start) return null;
            switch (content.Kind)
            {
                case PlanContentKind.Graphic when project.FindTemplate(content.Source) is Composition template:
                    var graphic = Add(track, nameof(Graphic), template.Name, start, Math.Min(maximumEnd, start + template.Length), place);
                    var element = (Graphic)graphic.Element;
                    (element.Composition, element.Text, element.Picture) = (template.Name, content.Text, content.Picture);
                    return graphic;

                case PlanContentKind.Webcam when passage.Take is { Video: string path } take:
                    return AddVideo(track, path, take.Start, start, maximumEnd, take.Length, place);

                case PlanContentKind.File when FileKinds.Get(content.Source) == FileKind.Picture:
                    var image = Add(track, nameof(Image), Path.GetFileName(content.Source), start, maximumEnd, place);
                    ((Image)image.Element).ImagePath = content.Source;
                    image.AnimatedProperties.First(x => x.Name == nameof(Image.Size)).SetValue(0, [project.Width, project.Height]);
                    return image;

                case PlanContentKind.File when content.End is double segmentEnd && input.GetLength(content.Source) is double length:
                    // It was chosen as a whole, therefore it is not limited to the longest shot
                    var segment = AddVideo(track, content.Source, content.Start, start, Math.Min(maximumEnd, start + Math.Max(1, ToFrames(segmentEnd - content.Start))), length, place);
                    if (segment is not null) segments.Add(segment, (content.Start, segmentEnd));
                    return segment;

                case PlanContentKind.File when input.GetLength(content.Source) is double length:
                    // Something else follows if there is something
                    var end = settings.FillsGaps && input.Videos.Count > 0 ? Math.Min(maximumEnd, start + ToFrames(settings.LongestShot)) : maximumEnd;
                    // The rest would only be a flash
                    if (maximumEnd - end < ToFrames(FootageVideo.MinimumLength)) end = maximumEnd;
                    return AddVideo(track, content.Source, content.Start, start, end, length, place);

                default:
                    return null;
            }
        }

        /// <param name="length">Of the whole file</param>
        private Layer? AddVideo(VideoTrack track, string path, double sourceStart, int start, int maximumEnd, double length, PlanPlace place)
        {
            var end = Math.Min(maximumEnd, start + (int)Math.Floor((length - sourceStart) * project.Fps));
            if (end <= start) return null;
            var clip = Add(track, nameof(Video), Path.GetFileName(path), start, end, place);
            var element = (Video)clip.Element;
            (element.VideoPath, element.VideoStart) = (path, (float)sourceStart);
            // The voice is recorded separately, and everything else would disturb it
            clip.AnimatedProperties.First(x => x.Name == nameof(Video.Volume)).SetValue(0, [0]);
            return clip;
        }

        /// <summary>A part of a track that can not be filled</summary>
        /// <param name="Clip">null if nothing has to be there</param>
        private record Occupied(int Start, int End, Layer? Clip);

        private void FillGaps(VideoTrack track, PlanColumn column)
        {
            var footage = new Footage(input.Videos);
            var occupied = video.GetClips(track).Select(x => new Occupied(x.Start, x.End, x))
                .Concat(input.Passages.Select((x, i) => (Contents: input.GetContents(x, column), Index: i))
                    .Where(x => x.Contents is [{ Kind: PlanContentKind.Nothing }]).Select(x => new Occupied(borders[x.Index], borders[x.Index + 1], null)))
                .OrderBy(x => x.Start).ToArray();
            for (int i = 0; i <= occupied.Length; i++)
            {
                var previous = i > 0 ? occupied[i - 1] : null;
                var next = i < occupied.Length ? occupied[i] : null;
                if (previous?.Clip?.Element is Video used) footage.Use(used.VideoPath, used.VideoStart + ToSeconds(previous.End - previous.Start));
                FillGap(track, column, footage, previous, next);
            }
        }

        private void FillGap(VideoTrack track, PlanColumn column, Footage footage, Occupied? previous, Occupied? next)
        {
            // The clip can already be longer because of the gap before it
            var start = previous?.Clip?.End ?? previous?.End ?? 0;
            var end = next?.Start ?? borders[^1];
            var minimum = ToFrames(FootageVideo.MinimumLength);
            if (end - start < minimum)
            {
                var missing = CloseGap(previous?.Clip, next?.Clip, end - start);
                // A bit more than the segment is better than cutting off its end
                if (previous?.Clip is not null && segments.ContainsKey(previous.Clip)) missing = CloseGap(previous.Clip, next?.Clip, missing, isLimited: false);
                if (missing <= 0) return;
                // Makes room for something that is long enough
                if (previous?.Clip is not Layer clip || input.Videos.Count == 0 || clip.End + missing - minimum - clip.Start < minimum)
                {
                    // A bit more than the segment is better than a black flash
                    CloseGap(previous?.Clip, next?.Clip, missing, isLimited: false);
                    return;
                }
                end = clip.End + missing;
                start = clip.End = end - minimum;
            }

            // The picture changes together with the passage, if all parts are long enough
            foreach (var cut in borders.Append(end))
            {
                if (cut != end && (cut - start < minimum || end - cut < minimum)) continue;
                while (start < cut)
                {
                    // All of them have the same length, otherwise the last one could be very short
                    var rest = cut - start;
                    var count = Math.Clamp((int)Math.Ceiling(rest / (settings.LongestShot * project.Fps)), 1, Math.Max(1, rest / minimum));
                    var wanted = (int)Math.Ceiling(rest / (double)count);
                    // The rest can not be filled with another one
                    var found = rest < 2 * minimum ? footage.NextWhole(ToSeconds(rest)) ?? footage.Next(ToSeconds(wanted)) : footage.Next(ToSeconds(wanted));
                    if (found is not var (path, shot)) return;
                    var source = input.GetLength(path) ?? shot.End;
                    var sourceStart = shot.Start;
                    var length = Math.Clamp(ToFrames(shot.Length), 1, wanted);
                    if (rest - length is > 0 and var missing && missing < minimum)
                    {
                        // Only the end of the part does not fit then, the next one would be a flash otherwise
                        if (rest - minimum >= minimum) length = rest - minimum;
                        else
                        {
                            length = rest;
                            // Begins earlier if the file ends before
                            sourceStart = Math.Clamp(source - ToSeconds(rest + 1), 0, sourceStart);
                        }
                    }
                    var passage = Math.Max(0, Array.FindLastIndex(borders, borders.Length - 2, x => x <= start));
                    if (AddVideo(track, path, sourceStart, start, start + length, source, new(passage, column, false)) is not Layer clip) return;
                    start = clip.End;
                }
            }
        }

        /// <summary>Nothing new for a moment, the clips beside it become longer if their files are.</summary>
        /// <param name="isLimited">Segments stay as they are</param>
        /// <returns>The length that is still empty</returns>
        private int CloseGap(Layer? previous, Layer? next, int length, bool isLimited = true)
        {
            if (length <= 0) return 0;
            if (previous?.Element is Image)
            {
                previous.End += length;
                return 0;
            }
            if (previous?.Element is Video video && GetLength(video.VideoPath) is double source)
            {
                if (isLimited && segments.TryGetValue(previous, out var segment)) source = Math.Min(source, segment.End);
                var added = Math.Clamp((int)Math.Floor((source - video.VideoStart) * project.Fps) - (previous.End - previous.Start), 0, length);
                previous.End += added;
                length -= added;
            }
            if (next?.Element is Image)
            {
                next.Start -= length;
                return 0;
            }
            if (length > 0 && next?.Element is Video later)
            {
                var first = isLimited && segments.TryGetValue(next, out var segment) ? segment.Start : 0;
                var added = Math.Clamp((int)Math.Floor((later.VideoStart - first) * project.Fps), 0, length);
                next.Start -= added;
                later.VideoStart = Math.Max(0, later.VideoStart - (float)ToSeconds(added));
                length -= added;
            }
            return length;
        }

        private double? GetLength(string path) => input.Passages.FirstOrDefault(x => x.Take?.Video == path)?.Take!.Length ?? input.GetLength(path);

        #endregion

        #region Sounds

        private void AddVoice()
        {
            var track = new VideoTrack("Voice", TrackKind.Audio);
            video.Tracks.Add(track);
            if (!input.HasVoice) return;
            for (int i = 0; i < input.Passages.Count; i++)
            {
                if (input.Passages[i].Take is not Take take) continue;
                var end = Math.Min(borders[i] + Math.Max(1, ToFrames(take.UsedLength)), borders[i + 1]);
                if (end <= borders[i]) continue;
                var clip = Add(track, nameof(Audio), input.Passages[i].Text.ReplaceLineEndings(" "), borders[i], end, new(i, null, true));
                var element = (Audio)clip.Element;
                (element.AudioPath, element.AudioStart) = (take.Path, (float)take.Start);
            }
        }

        private void AddMusic()
        {
            var track = new VideoTrack("Music", TrackKind.Audio);
            video.Tracks.Add(track);
            var sounds = input.Music.Select(x => (Path: x, Length: (int)Math.Floor((input.GetLength(x) ?? 0) * project.Fps))).Where(x => x.Length > project.Fps).ToArray();
            if (sounds.Length == 0 || input.Passages.Count == 0) return;

            var keyframes = CreateMusicVolume();
            Layer? last = null;
            for (int i = 0, start = 0; start < borders[^1]; i++)
            {
                var (path, length) = sounds[i % sounds.Length];
                var end = Math.Min(borders[^1], start + length);
                last = Add(track, nameof(Audio), Path.GetFileName(path), start, end, new(0, null, false));
                ((Audio)last.Element).AudioPath = path;
                var volume = last.AnimatedProperties.First(x => x.Name == nameof(Audio.Volume));
                volume.SetValue(0, [settings.LowersMusic ? MusicVolume : LoweredMusicVolume]);
                // Together with the ones around it, so that the volume continues in the middle of a ramp
                var first = Math.Max(0, keyframes.FindLastIndex(x => x.Frame <= start));
                foreach (var (frame, value) in keyframes.Skip(first).TakeWhile((x, j) => j == 0 || keyframes[first + j - 1].Frame < end)) volume.SetKeyframe(frame, [value]);
                start = end;
            }
            last!.FadeOutLength = Math.Min(ToFrames(MusicFade), last.End - last.Start);
        }

        private List<(int Frame, double Volume)> CreateMusicVolume()
        {
            if (!settings.LowersMusic || !input.HasVoice) return [];
            var spoken = new List<(int Start, int End)>();
            for (int i = 0; i < input.Passages.Count; i++)
            {
                if (input.Passages[i].Take is null) continue;
                var end = Math.Min(borders[i] + ToFrames(input.Passages[i].Length), borders[i + 1]);
                if (spoken.Count > 0 && borders[i] - spoken[^1].End < ToFrames(MinimumLoudLength)) spoken[^1] = (spoken[^1].Start, end);
                else spoken.Add((borders[i], end));
            }
            var ramp = Math.Max(1, ToFrames(MusicRamp));
            var result = new List<(int, double)>();
            foreach (var (start, end) in spoken)
            {
                if (start >= ramp) result.Add((start - ramp, MusicVolume));
                result.Add((start, LoweredMusicVolume));
                result.Add((end, LoweredMusicVolume));
                result.Add((end + ramp, MusicVolume));
            }
            return result;
        }

        #endregion
    }
}
