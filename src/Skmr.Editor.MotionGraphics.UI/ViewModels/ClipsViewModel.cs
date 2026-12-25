using Avalonia.Media.Imaging;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.Sound;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VideoElement = Skmr.Editor.MotionGraphics.Elements.Video;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>
    /// The clips of the video and their tracks. A clip is a layer that belongs to a track. Clips that overlap on it fade into each other.
    /// The selected clip is the selected layer.
    /// </summary>
    public class ClipsViewModel(DocumentViewModel document, LayersViewModel layers, PlaybackViewModel playback, MediaViewModel media, ScriptBlocksViewModel blocks)
    {
        private Project Project => document.Project;
        private Composition Video => Project.Main;

        public Layer? Selected => layers.Selected;
        public IReadOnlyList<VideoTrack> Tracks => Video.Tracks;

        /// <summary>Whether clips snap to other ones and to the playhead</summary>
        public bool IsSnapping { get; private set; } = true;
        public event Action? IsSnappingChanged;

        public void ToggleSnapping()
        {
            IsSnapping = !IsSnapping;
            IsSnappingChanged?.Invoke();
        }

        #region Selection

        // Several clips that were selected one after the other, only valid while the selected one belongs to them
        private readonly List<Layer> marked = [];

        /// <summary>The selected clips, always with all others of their groups</summary>
        public IReadOnlySet<Layer> Selection => Selected is null ? new HashSet<Layer>() : AddGroups(marked.Contains(Selected) ? marked : [Selected]);

        private HashSet<Layer> AddGroups(IEnumerable<Layer> clips)
        {
            var result = clips.Where(Video.Layers.Contains).ToHashSet();
            var groups = result.Select(x => x.Group).Where(x => x != 0).ToHashSet();
            result.UnionWith(Video.Layers.Where(x => groups.Contains(x.Group)));
            return result;
        }

        /// <param name="isAdding">The other ones stay selected. A clip that is already selected is removed from them.</param>
        public void Select(Layer clip, bool isAdding = false)
        {
            var selection = Selection;
            if (!isAdding)
            {
                // So that several can be dragged
                if (!selection.Contains(clip)) marked.Clear();
                else if (!marked.Contains(clip)) marked.Add(clip);
                layers.Select(clip);
                return;
            }

            marked.Clear();
            marked.AddRange(selection);
            if (selection.Contains(clip)) marked.RemoveAll(AddGroups([clip]).Contains);
            else marked.Add(clip);
            layers.Select(marked.LastOrDefault());
            document.Notify(Change.Selection);
        }

        private int GetFreeGroup() => Video.Layers.Select(x => x.Group).DefaultIfEmpty(0).Max() + 1;

        public bool CanGroup => Selection is { Count: > 1 } selection && (selection.First().Group is var group && group == 0 || selection.Any(x => x.Group != group));
        public bool CanUngroup => Selection is { Count: > 1 } selection && selection.Any(x => x.Group != 0);

        /// <summary>From now on the selected clips are edited together.</summary>
        public void Group()
        {
            if (CanGroup) SetGroup(GetFreeGroup());
        }

        public void Ungroup()
        {
            if (CanUngroup) SetGroup(0);
        }

        private void SetGroup(int group)
        {
            document.CompleteInput();
            foreach (var clip in Selection) clip.Group = group;
            marked.Clear();
            CompleteEdit();
        }

        #endregion

        public IEnumerable<Layer> GetClips(VideoTrack track) => Video.GetClips(track);

        /// <summary>What a clip shows, for example the text of a title</summary>
        public string GetTitle(Layer clip)
        {
            if (clip.Element is not Graphic graphic) return clip.Name;
            if (Project.FindTemplate(graphic.Composition) is not Composition source) return graphic.Composition;
            if (graphic.Text.Trim().Length > 0 && TemplateContent.IsUsed(source, TemplateContent.TextPlaceholder)) return graphic.Text;
            return graphic.Picture.Length > 0 && TemplateContent.IsUsed(source, TemplateContent.PicturePlaceholder) ? Path.GetFileName(graphic.Picture) : source.Name;
        }

        /// <returns>The file that is shown or heard, null for graphics</returns>
        public MediaFile? GetFile(Layer clip) => clip.Element switch
        {
            Video { VideoPath.Length: > 0 } video => media.Get(video.VideoPath),
            Audio { AudioPath.Length: > 0 } audio => media.Get(audio.AudioPath),
            Image { ImagePath.Length: > 0 } image => media.Get(image.ImagePath),
            _ => null,
        };

        public int FramesPerSecond => Project.Fps;

        /// <inheritdoc cref="MediaViewModel.GetFrame"/>
        public Bitmap? GetFrame(MediaFile file, long time, long step) => media.GetFrame(file, time, step);

        /// <returns>null until it is loaded, which begins with the first call</returns>
        public Waveform? GetWaveform(MediaFile file)
        {
            media.LoadWaveform(file);
            return file.Waveform;
        }

        #region Limits

        /// <returns>In frames, null if it is unlimited or not known yet</returns>
        private int? GetSourceLength(Layer clip) => clip.Element is Graphic graphic
            ? Project.FindTemplate(graphic.Composition)?.Length
            : GetFile(clip)?.Duration is TimeSpan duration ? Math.Max(1, (int)Math.Round(duration.TotalSeconds * Project.Fps)) : null;

        private int GetSourceStart(Layer clip) => clip.Element is ITimedElement timed ? (int)Math.Round(timed.SourceStart * Project.Fps) : int.MaxValue;

        /// <summary>A place for a clip, relative to the first one of several</summary>
        private readonly record struct Place(VideoTrack Track, int Offset, int Length);

        /// <returns>The nearest position at which none of the places is occupied, null if there is none</returns>
        /// <param name="ignored">The clips that are moved</param>
        /// <param name="isForward">It can not be earlier</param>
        /// <param name="canFade">The position itself is also possible if the clips overlap only partly there</param>
        private int? FindFree(IReadOnlyList<Place> places, int start, IReadOnlySet<Layer>? ignored = null, bool isForward = false, bool canFade = false)
        {
            // They can not be separated, therefore no position would be possible
            var tracks = places.GroupBy(x => x.Track).ToArray();
            if (!tracks.All(x => ClipTrack.IsPossible(x.Select(y => (y.Offset, y.Offset + y.Length))))) return null;

            var minimum = -places.Min(x => x.Offset);
            var maximum = Project.MaximumLength - places.Max(x => x.Offset + x.Length);
            if (minimum > maximum) return null;
            start = Math.Clamp(start, minimum, maximum);
            if (isForward) minimum = start;

            if (canFade && tracks.All(x => ClipTrack.IsPossible(x.Select(y => (start + y.Offset, start + y.Offset + y.Length))
                .Concat(GetClips(x.Key).Where(y => ignored?.Contains(y) != true).Select(y => (y.Start, y.End)))))) return start;

            var occupied = places.SelectMany(place => GetClips(place.Track).Where(x => ignored?.Contains(x) != true).Select(x => (Place: place, Clip: x))).ToArray();
            return occupied.Select(x => x.Clip.End - x.Place.Offset).Concat(occupied.Select(x => x.Clip.Start - x.Place.Offset - x.Place.Length)).Append(start)
                .Where(x => x >= minimum && x <= maximum
                    && occupied.All(y => x + y.Place.Offset >= y.Clip.End || x + y.Place.Offset + y.Place.Length <= y.Clip.Start))
                .Select(x => (int?)x).MinBy(x => Math.Abs((long)x! - start));
        }

        /// <returns>The nearest place on the track that is long enough</returns>
        public int FindFree(VideoTrack track, int start, int length, bool isForward = false, bool canFade = false)
            => FindFree([new Place(track, 0, length)], start, isForward: isForward, canFade: canFade) ?? start;

        /// <param name="ignored">Not the ones that are moved together with it</param>
        public IEnumerable<int> GetSnapFrames(Layer? ignored)
        {
            var moved = ignored is null ? null : GetEdited(ignored);
            return Video.Layers.Where(x => moved?.Contains(x) != true).SelectMany(x => new[] { x.Start, x.End }).Append(0).Append(playback.CurrentFrame);
        }

        #endregion

        #region Adding

        /// <summary>A new clip that is not a part of the video yet</summary>
        public Layer Create(Composition graphic, TemplateContent? content = null)
        {
            var clip = Project.CreateLayer(nameof(Graphic));
            var element = (Graphic)clip.Element;
            clip.Name = element.Composition = graphic.Name;
            // The first block of the script that uses it shows what it is made for
            content ??= blocks.FindContent(graphic) ?? new TemplateContent(graphic.Name);
            (element.Text, element.Picture) = (content.Text, content.Picture);
            clip.End = graphic.Length;
            return clip;
        }

        /// <param name="path">Of a video, sound or picture</param>
        public Layer Create(string path)
        {
            var kind = FileKinds.Get(path);
            var clip = Project.CreateLayer(kind switch { FileKind.Audio => nameof(Audio), FileKind.Picture => nameof(Image), _ => nameof(Video) });
            clip.Name = Path.GetFileName(path);
            switch (clip.Element)
            {
                case Video video: video.VideoPath = path; break;
                case Audio audio: audio.AudioPath = path; break;
                case Image image:
                    image.ImagePath = path;
                    clip.AnimatedProperties.First(x => x.Name == nameof(Image.Size)).SetValue(0, [Project.Width, Project.Height]);
                    break;
            }
            clip.End = GetSourceLength(clip) ?? Project.DefaultLength;
            return clip;
        }

        public static TrackKind GetKind(Layer clip) => clip.Element switch
        {
            Audio => TrackKind.Audio,
            Graphic => TrackKind.Graphic,
            _ => TrackKind.Video,
        };

        /// <summary>Sounds have their own tracks, everything else can be on any other.</summary>
        public static bool IsSuitable(VideoTrack track, Layer clip) => track.IsAudio == (GetKind(clip) == TrackKind.Audio);

        /// <returns>The track itself or the closest one that is suitable, null if there is none</returns>
        public VideoTrack? FindSuitable(VideoTrack track, Layer clip)
        {
            var index = Video.Tracks.IndexOf(track);
            return Tracks.Where(x => IsSuitable(x, clip)).MinBy(x => Math.Abs(Video.Tracks.IndexOf(x) - index));
        }

        /// <param name="track">null for a new one</param>
        public void Insert(Layer clip, VideoTrack? track, int start) => WhenOpened(clip, () => InsertNow(clip, track, start));

        // The length of a file that was just added is not known yet
        private async void WhenOpened(Layer clip, Action insert)
        {
            if (GetFile(clip) is { Opened.Task: { IsCompleted: false } opened })
            {
                var project = Project;
                await opened;
                if (Project != project) return;
                UpdateLength(clip);
            }
            insert();
        }

        /// <summary>For a new clip, sets the length of its file as soon as it is known.</summary>
        public void UpdateLength(Layer clip)
        {
            if (clip.Element is not (Graphic or Image) && GetSourceLength(clip) is int length) clip.End = clip.Start + length;
        }

        private void InsertNow(Layer clip, VideoTrack? track, int start)
        {
            document.CompleteInput();
            Add(clip, track, start, canFade: true);
            if (CreateSound(clip) is Layer sound)
            {
                sound.Track = FindSoundTrack(clip, clip.Track) ?? CreateTrack(TrackKind.Audio);
                Video.Layers.Add(sound);
                clip.Group = sound.Group = GetFreeGroup();
                // Otherwise it would be audible twice
                clip.AnimatedProperties.First(x => x.Name == nameof(VideoElement.Volume)).SetValue(0, [0]);
            }
            Complete(clip);
        }

        /// <returns>The sound of a video at the same time as an own clip, null if it has none</returns>
        public Layer? CreateSound(Layer clip)
        {
            if (clip.Element is not VideoElement video || GetFile(clip)?.HasSound != true) return null;
            var sound = Project.CreateLayer(nameof(Audio));
            var element = (Audio)sound.Element;
            (sound.Name, element.AudioPath, element.AudioStart) = (clip.Name, video.VideoPath, video.VideoStart);
            (sound.Start, sound.End) = (clip.Start, clip.End);
            return sound;
        }

        /// <param name="videoTrack">Where the picture is</param>
        /// <returns>The first one that is free during the clip, null if a new one is needed</returns>
        public VideoTrack? FindSoundTrack(Layer clip, VideoTrack? videoTrack)
        {
            bool IsOverlapping(Layer other) => other != clip && other.End > clip.Start && other.Start < clip.End;

            // The sounds fade together with the pictures
            var groups = videoTrack is null ? [] : GetClips(videoTrack).Where(IsOverlapping).Select(x => x.Group).Where(x => x != 0).ToArray();
            var fading = Tracks.FirstOrDefault(x => x.IsAudio && GetClips(x).Any(y => groups.Contains(y.Group)) && GetClips(x).Where(IsOverlapping).All(y => groups.Contains(y.Group))
                && FindFree(x, clip.Start, clip.End - clip.Start, canFade: true) == clip.Start);
            return fading ?? Tracks.FirstOrDefault(x => x.IsAudio && !GetClips(x).Any(IsOverlapping));
        }

        private void Add(Layer clip, VideoTrack? track, int start, bool isForward = false, bool canFade = false)
        {
            clip.Track = track ?? CreateTrack(GetKind(clip));
            clip.Shift(FindFree(clip.Track, start, clip.End - clip.Start, isForward: isForward, canFade: canFade) - clip.Start);
            Video.Layers.Add(clip);
        }

        // At the end of the video the next clip continues it, the last frame is still a part of the previous one
        private int GetInsertPosition() => Video.Layers.Count == 0 ? 0 : playback.CurrentFrame >= Video.Length - 1 ? Video.Length : playback.CurrentFrame;

        /// <summary>Adds a clip at the playhead, which moves behind it so that the next one follows.</summary>
        public void InsertAtPlayhead(Layer clip) => WhenOpened(clip, () => InsertAtPlayheadNow(clip));

        private void InsertAtPlayheadNow(Layer clip)
        {
            var start = GetInsertPosition();
            var kind = GetKind(clip);
            // The lower ones first, so that the other ones remain for what lies above
            var tracks = Tracks.Where(x => x.Kind == kind);
            var track = (kind == TrackKind.Audio ? tracks : tracks.Reverse()).FirstOrDefault(x => FindFree(x, start, clip.End - clip.Start) == start);
            InsertNow(clip, track, start);
            playback.GoTo(clip.End);
        }

        /// <summary>Adds the graphics of all blocks one after the other, beginning at the playhead.</summary>
        public void InsertScriptGraphics()
        {
            document.CompleteInput();
            var start = GetInsertPosition();
            var track = Tracks.FirstOrDefault(x => x.Kind == TrackKind.Graphic);
            Layer? last = null;
            foreach (var (template, content) in blocks.GetGraphics().ToArray())
            {
                last = Create(template, content);
                Add(last, track, start, isForward: true);
                track = last.Track;
                start = last.End;
            }
            if (last is not null) Complete(last);
        }

        #endregion

        #region Editing

        private void Complete(Layer? selected)
        {
            Project.UpdateClips();
            layers.Select(selected);
            document.Commit();
            document.Notify(Change.All);
        }

        /// <summary>Has to be called after a clip was moved or trimmed, until then the length of the video stays the same.</summary>
        public void CompleteEdit() => Complete(Selected);

        // The clip belongs to a group or to the selected ones
        private IReadOnlySet<Layer> GetEdited(Layer clip) => Selection is var selection && selection.Contains(clip) ? selection : AddGroups([clip]);

        /// <summary>Moves the clip as close as possible to the place, together with the others of its group.</summary>
        /// <param name="track">Has to be suitable</param>
        public void Move(Layer clip, VideoTrack track, int start)
        {
            var moved = GetEdited(clip);
            int? Find(VideoTrack newTrack) => FindFree([.. moved.Select(x => new Place(x == clip ? newTrack : x.Track!, x.Start - clip.Start, x.End - x.Start))], start, moved, canFade: true);
            // The other track can already contain another one of them
            if (Find(track) is int position) clip.Track = track;
            else if (Find(clip.Track!) is int other) position = other;
            else return;

            var offset = position - clip.Start;
            foreach (var other in moved) other.Shift(offset);
            Video.SortClips();
            document.Notify(Change.Values);
        }

        /// <summary>Changes the visible part, what is shown stays at its time. The others of the group that begin or end at the same time follow.</summary>
        public void Trim(Layer clip, int? start = null, int? end = null)
        {
            var group = AddGroups([clip]);
            if (start is int s)
            {
                var trimmed = group.Where(x => x.Start == clip.Start).ToArray();
                var minimum = trimmed.Max(GetMinimumStart);
                s = Math.Clamp(s, minimum, Math.Max(minimum, trimmed.Min(x => Video.GetStartRange(x).Maximum)));
                foreach (var other in trimmed) CutStart(other, s);
            }
            if (end is int e)
            {
                var trimmed = group.Where(x => x.End == clip.End).ToArray();
                var minimum = trimmed.Max(x => Video.GetEndRange(x).Minimum);
                e = Math.Clamp(e, minimum, Math.Max(minimum, trimmed.Min(GetMaximumEnd)));
                foreach (var other in trimmed) other.End = e;
            }
            document.Notify(Change.Values);
        }

        private int GetMinimumStart(Layer clip) => (int)Math.Max(Video.GetStartRange(clip).Minimum, (long)clip.Start - GetSourceStart(clip));

        private int GetMaximumEnd(Layer clip)
        {
            var maximum = Video.GetEndRange(clip).Maximum;
            return GetSourceLength(clip) is int length ? Math.Min(maximum, clip.Start + length - GetSourceStart(clip)) : maximum;
        }

        private void CutStart(Layer clip, int start)
        {
            if (clip.Element is ITimedElement timed) timed.SourceStart = Math.Max(0, timed.SourceStart + (start - clip.Start) / (float)Project.Fps);
            clip.Start = start;
        }

        // The parts would cover each other completely
        private bool IsFading(Layer clip, int frame) => GetClips(clip.Track!)
            .Any(x => x != clip && x.End > clip.Start && x.Start < clip.End && frame >= Math.Max(x.Start, clip.Start) && frame <= Math.Min(x.End, clip.End));

        /// <summary>Whether <see cref="Split"/> would do something</summary>
        public bool CanSplit => GetSplitClips().Length > 0;

        private Layer[] GetSplitClips()
        {
            var frame = playback.CurrentFrame;
            var clips = (Selected is null ? Video.Layers : (IEnumerable<Layer>)Selection).Where(x => x.Start < frame && x.End > frame).ToArray();
            var fading = clips.Where(x => IsFading(x, frame)).ToArray();
            // Groups are only divided as a whole
            return [.. clips.Except(fading).Where(x => x.Group == 0 || fading.All(y => y.Group != x.Group))];
        }

        /// <summary>Divides the selected clips at the playhead, or all clips there if none is selected. It is not possible while clips fade.</summary>
        public void Split()
        {
            document.CompleteInput();
            var frame = playback.CurrentFrame;
            var clips = GetSplitClips();
            if (clips.Length == 0) return;

            var selected = Selected;
            var copies = Copy(clips);
            foreach (var (clip, second) in copies)
            {
                CutStart(second, frame);
                clip.End = frame;
                Video.Layers.Add(second);
            }
            marked.Clear();
            Complete(selected is null ? null : copies.GetValueOrDefault(selected, selected));
        }

        // The copies of a group are a new one
        private Dictionary<Layer, Layer> Copy(IEnumerable<Layer> clips)
        {
            var groups = new Dictionary<int, int> { [0] = 0 };
            var free = GetFreeGroup();
            return clips.ToDictionary(x => x, clip =>
            {
                var result = Project.LoadLayer(Project.SaveLayer(clip));
                result.Track = clip.Track;
                if (!groups.TryGetValue(clip.Group, out var group)) groups.Add(clip.Group, group = free++);
                result.Group = group;
                return result;
            });
        }

        /// <summary>The copies follow the selected clips.</summary>
        public void Duplicate()
        {
            if (Selected is not Layer clip) return;
            document.CompleteInput();
            var selection = Selection;
            var begin = selection.Min(x => x.Start);
            if (FindFree([.. selection.Select(x => new Place(x.Track!, x.Start - begin, x.End - x.Start))], selection.Max(x => x.End), isForward: true) is not int start) return;

            var copies = Copy(selection);
            foreach (var copy in copies.Values)
            {
                copy.Shift(start - begin);
                Video.Layers.Add(copy);
            }
            marked.Clear();
            marked.AddRange(copies.Values);
            Complete(copies[clip]);
        }

        public void Delete()
        {
            if (Selected is null) return;
            document.CompleteInput();
            var selection = Selection;
            Video.Layers.RemoveAll(selection.Contains);
            Complete(null);
        }

        #endregion

        #region Tracks

        // New videos lie above the old ones, sounds are below everything
        private VideoTrack CreateTrack(TrackKind kind)
        {
            var name = kind switch { TrackKind.Audio => "Audio", TrackKind.Video => "Video", _ => "Motion graphics" };
            var number = kind == TrackKind.Graphic ? 1 : Tracks.Count(x => x.Kind == kind) + 1;
            string GetName() => kind == TrackKind.Graphic && number == 1 ? name : $"{name} {number}";
            while (Tracks.Any(x => x.Name == GetName())) number++;

            var track = new VideoTrack(GetName(), kind);
            var index = kind switch
            {
                TrackKind.Audio => Tracks.Count,
                TrackKind.Video => Video.Tracks.FindIndex(x => x.Kind != TrackKind.Graphic),
                _ => 0,
            };
            Video.Tracks.Insert(index < 0 ? Tracks.Count : index, track);
            return track;
        }

        public void AddTrack(TrackKind kind)
        {
            document.CompleteInput();
            CreateTrack(kind);
            CompleteEdit();
        }

        public void RenameTrack(VideoTrack track, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Trim() == track.Name) return;
            track.Name = name.Trim();
            document.Commit();
            document.Notify(Change.Structure);
        }

        public void ToggleTrack(VideoTrack track)
        {
            track.IsVisible = !track.IsVisible;
            document.Commit();
            document.Notify(Change.Values);
        }

        /// <param name="offset">Negative to move it up, which is to the front</param>
        public void MoveTrack(VideoTrack track, int offset)
        {
            var index = Video.Tracks.IndexOf(track);
            if (index < 0 || index + offset < 0 || index + offset >= Tracks.Count) return;
            Video.Tracks.RemoveAt(index);
            Video.Tracks.Insert(index + offset, track);
            CompleteEdit();
        }

        /// <summary>Also deletes its clips.</summary>
        public void DeleteTrack(VideoTrack track)
        {
            document.CompleteInput();
            Video.Layers.RemoveAll(x => x.Track == track);
            Video.Tracks.Remove(track);
            Complete(Selected is not null && Video.Layers.Contains(Selected) ? Selected : null);
        }

        #endregion
    }
}
