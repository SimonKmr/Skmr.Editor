using Avalonia.Media.Imaging;
using VideoElement = Skmr.Editor.MotionGraphics.Elements.Video;
using Skmr.Editor.App.Models;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Sound;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.MotionGraphics.Elements;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Skmr.Editor.App.ViewModels
{
    /// <summary>What the mouse does with the clips</summary>
    public enum ClipTool
    {
        /// <summary>Only selects clips, also several with a frame. Nothing can be moved by accident.</summary>
        Select,
        /// <summary>Moves, trims and fades clips</summary>
        Edit,
    }

    /// <summary>
    /// The clips of the video and their tracks. A clip is a layer that belongs to a track. Clips that overlap on it fade into each other, the others can fade in and out.
    /// The selected clip is the selected layer.
    /// </summary>
    public class ClipsViewModel(DocumentViewModel document, LayersViewModel layers, PlaybackViewModel playback, MediaViewModel media, ScriptBlocksViewModel blocks, NotesViewModel notes)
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

        /// <summary>Whether everything after a clip follows when it is trimmed or deleted</summary>
        public bool IsRippling { get; private set; }
        public event Action? IsRipplingChanged;

        public void ToggleRippling()
        {
            IsRippling = !IsRippling;
            IsRipplingChanged?.Invoke();
        }

        public ClipTool Tool { get; private set; } = ClipTool.Edit;
        public event Action? ToolChanged;

        public void Use(ClipTool tool)
        {
            if (tool == Tool) return;
            Tool = tool;
            ToolChanged?.Invoke();
        }

        #region Selection

        // Several clips that were selected one after the other, only valid while the selected one belongs to them
        private List<Layer> marked => layers.Marked;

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
                else if (!marked.Contains(clip) || !marked.Contains(Selected!))
                {
                    // Can still contain clips that are not selected anymore
                    marked.Clear();
                    marked.AddRange(selection);
                }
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

        /// <summary>Selects several clips and the others of their groups, nothing if there are none.</summary>
        public void Select(IEnumerable<Layer> clips)
        {
            var selection = AddGroups(clips);
            if (selection.SetEquals(Selection)) return;
            marked.Clear();
            marked.AddRange(Video.Layers.Where(selection.Contains));
            // The settings at the right side stay as long as possible
            layers.Select(Selected is not null && selection.Contains(Selected) ? Selected : marked.FirstOrDefault());
            document.Notify(Change.Selection);
        }

        /// <summary>Only the clip and its group stay selected.</summary>
        public void SelectOnly(Layer clip)
        {
            marked.Clear();
            layers.Select(clip);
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
            foreach (var clip in Selection)
            {
                KeepFade(clip, isStart: true);
                KeepFade(clip, isStart: false);
            }
            foreach (var clip in Selection.ToArray()) clip.Group = group;
            marked.Clear();
            CompleteEdit();
        }

        #endregion

        // It could come from the picture, which does not belong to the sound anymore
        private void KeepFade(Layer clip, bool isStart)
        {
            var source = Video.GetFadeSource(clip, isStart);
            if (source == clip || HasTransition(clip, isStart)) return;
            var length = GetFadeLength(clip, isStart);
            if (isStart) (clip.FadeInLength, clip.Fade) = (length, source.Fade);
            else (clip.FadeOutLength, clip.FadeOut) = (length, source.FadeOut);
        }

        public IEnumerable<Layer> GetClips(VideoTrack track) => Video.GetClips(track);

        /// <inheritdoc cref="Composition.GetFade"/>
        public (int First, int Last) GetFade(Layer clip) => Video.GetFade(clip);

        /// <inheritdoc cref="Composition.GetFadeEasing"/>
        public Easing? GetFadeEasing(Layer clip, bool isStart) => Video.GetFadeEasing(clip, isStart);

        /// <summary>The clip fades into another one there, or its picture does. Otherwise <see cref="SetFadeLength"/> can be used.</summary>
        public bool HasTransition(Layer clip, bool isStart) => Video.GetTransition(clip, isStart) is not null;

        /// <returns>In frames, 0 without a fade</returns>
        public int GetFadeLength(Layer clip, bool isStart)
        {
            var (first, last) = GetFade(clip);
            return isStart ? first - clip.Start : clip.End - last;
        }

        /// <summary>Lets the picture and its sound fade in or out, as far as there is space beside the other fade. <see cref="CompleteEdit"/> has to follow.</summary>
        public void SetFadeLength(Layer clip, bool isStart, int length)
        {
            if (HasTransition(clip, isStart)) return;
            // The picture and its sound can have different lengths, a shorter sound does not limit its picture
            var partners = Video.GetFadePartners(clip, isStart).Where(x => x == clip || !HasTransition(x, isStart)).ToArray();
            var limiting = clip.Track?.IsAudio == true ? partners : [clip];
            length = Math.Clamp(length, 0, Math.Max(0, limiting.Min(x => x.End - x.Start - GetFadeLength(x, !isStart))));
            foreach (var x in limiting)
            {
                // It can have been shortened, it would become longer again otherwise
                if (!HasTransition(x, !isStart)) Set(x, !isStart, GetFadeLength(x, !isStart));
            }
            foreach (var x in partners) Set(x, isStart, length);
            document.Notify(Change.Values);

            static void Set(Layer clip, bool isStart, int value)
            {
                if (isStart) clip.FadeInLength = value;
                else clip.FadeOutLength = value;
            }
        }

        /// <summary>Changes the fade for the picture and its sound, <see cref="CompleteEdit"/> has to follow.</summary>
        public void SetFadeEasing(Layer clip, bool isStart, Easing easing)
        {
            var later = Video.GetTransition(clip, isStart);
            if (later is not null) (clip, isStart) = (later, true);
            foreach (var other in Video.GetFadePartners(clip, isStart).Where(x => x == clip || later is not null || !HasTransition(x, isStart)).ToArray())
            {
                if (isStart) other.Fade = easing;
                else other.FadeOut = easing;
            }
            document.Notify(Change.Values);
        }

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

        #region Markers

        /// <summary>A marker of the file that a clip shows</summary>
        public readonly record struct ClipMarker(int Frame, TimeNote Note);

        /// <param name="isAll">Also those that become visible when the clip is longer</param>
        public IEnumerable<ClipMarker> GetMarkers(Layer clip, bool isAll = false)
        {
            if (GetFile(clip) is not MediaFile file || clip.Element is not ITimedElement timed || notes.Get(file.Path) is { IsEmpty: true }) return [];
            var markers = notes.Get(file.Path).GetMarkers().Select(x => new ClipMarker(GetFrame(clip, timed, x), x)).Where(x => isAll || x.Frame >= clip.Start && x.Frame < clip.End);
            if (clip.Element is not Audio || file.Kind != FileKind.Video || clip.Group == 0) return markers;
            // The picture above the sound already shows them
            var pictures = Video.Layers.Where(x => x.Group == clip.Group && x.Element is Video video && video.VideoPath == file.Path).ToArray();
            return markers.Where(x => !pictures.Any(y => x.Frame >= y.Start && x.Frame < y.End && Math.Abs(GetFrame(y, (ITimedElement)y.Element, x.Note) - x.Frame) <= 1));

            int GetFrame(Layer layer, ITimedElement element, TimeNote note) => layer.Start + (int)Math.Round((note.Start.TotalSeconds - element.SourceStart) * Project.Fps);
        }

        #endregion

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
        /// <param name="bounds">Also have to stay inside of the video, but can not collide</param>
        /// <param name="canFade">The position itself is also possible if the clips overlap only partly there</param>
        private int? FindFree(IReadOnlyList<Place> places, int start, IReadOnlySet<Layer>? ignored = null, bool isForward = false, bool canFade = false, IReadOnlyList<Place>? bounds = null)
        {
            // They can not be separated, therefore no position would be possible
            var tracks = places.GroupBy(x => x.Track).ToArray();
            if (!tracks.All(x => ClipTrack.IsPossible(x.Select(y => (y.Offset, y.Offset + y.Length))))) return null;

            var all = places.Concat(bounds ?? []).ToArray();
            var minimum = -all.Min(x => x.Offset);
            var maximum = Project.MaximumLength - all.Max(x => x.Offset + x.Length);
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

        /// <summary>Its ends and its markers</summary>
        public IEnumerable<int> GetClipSnapFrames(Layer clip) => GetMarkers(clip).Select(x => x.Frame).Prepend(clip.End).Prepend(clip.Start);

        /// <param name="ignored">The clips that are moved or trimmed</param>
        public IEnumerable<int> GetSnapFrames(IReadOnlySet<Layer>? ignored)
        {
            return Video.Layers.Where(x => ignored?.Contains(x) != true).SelectMany(GetClipSnapFrames).Append(0).Append(playback.CurrentFrame);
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

        // The lengths of new clips that show only a segment, in frames
        private readonly ConditionalWeakTable<Layer, object> segments = [];

        /// <param name="path">Of a video, sound or picture</param>
        /// <param name="segment">Only this part of the file, null for all of it</param>
        public Layer Create(string path, TimeNote? segment = null)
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
            clip.End = Project.DefaultLength;
            if (segment is { End: TimeSpan end } && clip.Element is ITimedElement timed)
            {
                clip.Name = $"{clip.Name}, {segment.Name}";
                timed.SourceStart = (float)segment.Start.TotalSeconds;
                clip.End = Math.Max(1, (int)Math.Round((end - segment.Start).TotalSeconds * Project.Fps));
                segments.Add(clip, clip.End);
            }
            UpdateLength(clip);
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
            if (GetFile(clip) is { Opened: { IsCompleted: false } opened })
            {
                var project = Project;
                await opened;
                if (Project != project) return;
                UpdateLength(clip);
            }
            insert();
        }

        /// <summary>For a new clip, sets the length of its file as soon as it is known. A segment only becomes shorter if the file ends before.</summary>
        public void UpdateLength(Layer clip)
        {
            if (clip.Element is Graphic or Image || GetSourceLength(clip) is not int length) return;
            if (segments.TryGetValue(clip, out var segment)) length = Math.Clamp(length - GetSourceStart(clip), 1, (int)segment);
            clip.End = clip.Start + length;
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
        /// <returns>The first audible one that is free during the clip, null if a new one is needed</returns>
        public VideoTrack? FindSoundTrack(Layer clip, VideoTrack? videoTrack)
        {
            bool IsOverlapping(Layer other) => other != clip && other.End > clip.Start && other.Start < clip.End;

            // The sounds fade together with the pictures
            var groups = videoTrack is null ? [] : GetClips(videoTrack).Where(IsOverlapping).Select(x => x.Group).Where(x => x != 0).ToArray();
            var fading = Tracks.FirstOrDefault(x => x.IsAudio && x.IsVisible && GetClips(x).Any(y => groups.Contains(y.Group)) && GetClips(x).Where(IsOverlapping).All(y => groups.Contains(y.Group))
                && FindFree(x, clip.Start, clip.End - clip.Start, canFade: true) == clip.Start);
            return fading ?? Tracks.FirstOrDefault(x => x.IsAudio && x.IsVisible && !GetClips(x).Any(IsOverlapping));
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
        public void CompleteEdit()
        {
            addedTracks.Clear();
            Complete(Selected);
        }

        /// <returns>All clips that are moved together with this one, because of its group or the selection</returns>
        public IReadOnlySet<Layer> GetEdited(Layer clip) => Selection is var selection && selection.Contains(clip) ? selection : AddGroups([clip]);

        /// <summary>Where a clip was before a drag</summary>
        public readonly record struct ClipPosition(VideoTrack Track, int Start, int End);

        public IReadOnlyDictionary<Layer, ClipPosition> GetArrangement() => Video.Layers.ToDictionary(x => x, GetPosition);

        private static ClipPosition GetPosition(Layer clip) => new(clip.Track!, clip.Start, clip.End);

        // Were needed for sounds during the current drag, and are removed again if they are not used in the end
        private readonly List<VideoTrack> addedTracks = [];

        private static bool IsSound(Layer clip) => GetKind(clip) == TrackKind.Audio;

        /// <summary>
        /// Moves the clip as close as possible to the place, together with the others of its group.
        /// The sounds of videos never prevent that, they change to another track if there is something else.
        /// </summary>
        /// <param name="track">Has to be suitable</param>
        /// <param name="origin">From <see cref="GetArrangement"/> before a drag, so that the result does not depend on the way of the mouse</param>
        public void Move(Layer clip, VideoTrack track, int start, IReadOnlyDictionary<Layer, ClipPosition>? origin = null)
        {
            var moved = GetEdited(clip);
            if (!moved.Contains(clip)) return;
            Layer[] sounds = IsSound(clip) ? [] : [.. moved.Where(x => IsSound(x) && GetPictures(x).Any())];
            Place[] GetPlaces(IEnumerable<Layer> clips, VideoTrack newTrack) => [.. clips.Select(x => new Place(x == clip ? newTrack : x.Track!, x.Start - clip.Start, x.End - x.Start))];
            int? Find(VideoTrack newTrack) => FindFree(GetPlaces(moved.Except(sounds), newTrack), start, moved, canFade: true, bounds: GetPlaces(sounds, newTrack));

            // The other track can already contain another one of them
            if (Find(track) is not int position)
            {
                track = clip.Track!;
                if (Find(track) is not int other) return;
                position = other;
            }

            var offset = position - clip.Start;
            var trackCount = Tracks.Count;
            var soundTracks = FindSoundTracks(sounds, moved, x => x == clip ? track : x.Track!, offset, origin ?? GetArrangement());
            clip.Track = track;
            foreach (var (sound, soundTrack) in soundTracks) sound.Track = soundTrack;
            foreach (var other in moved) other.Shift(offset);

            foreach (var added in addedTracks.Where(x => !GetClips(x).Any()).ToArray())
            {
                addedTracks.Remove(added);
                Video.Tracks.Remove(added);
            }
            Video.SortClips();
            document.Notify(Tracks.Count == trackCount ? Change.Values : Change.Values | Change.Structure);
        }

        private IEnumerable<Layer> GetPictures(Layer sound) => sound.Group == 0 ? [] : Video.Layers.Where(x => x.Group == sound.Group && !IsSound(x));

        // Sounds of the same track stay together, so that they still fade into each other
        private Dictionary<Layer, VideoTrack> FindSoundTracks(Layer[] sounds, IReadOnlySet<Layer> moved, Func<Layer, VideoTrack> getTrack, int offset, IReadOnlyDictionary<Layer, ClipPosition> origin)
        {
            ClipPosition GetOrigin(Layer x) => origin.TryGetValue(x, out var position) ? position : GetPosition(x);
            ClipPosition GetResult(Layer x) => moved.Contains(x) ? new(getTrack(x), x.Start + offset, x.End + offset) : GetPosition(x);
            static bool IsOverlapping(ClipPosition x, ClipPosition y) => x.Start < y.End && y.Start < x.End;
            static bool IsFading(ClipPosition x, ClipPosition y) => x.Track == y.Track && IsOverlapping(x, y);
            bool ArePicturesFading(Layer sound, Layer other, Func<Layer, ClipPosition> getPosition)
                => GetPictures(sound).Any(x => GetPictures(other).Any(y => x != y && IsFading(getPosition(x), getPosition(y))));

            // Sounds fade together with their pictures. Everything else was arranged like this on purpose, and stays as it is.
            bool CanFade(Layer sound, Layer other) => ArePicturesFading(sound, other, GetResult)
                || IsFading(GetOrigin(sound), GetOrigin(other)) && !ArePicturesFading(sound, other, GetOrigin);

            var result = new Dictionary<Layer, VideoTrack>();
            var remaining = moved.Where(x => IsSound(x) && !sounds.Contains(x)).ToArray();
            bool IsFree(Layer[] group, VideoTrack track)
            {
                var others = GetClips(track).Where(x => !moved.Contains(x)).ToArray();
                var placed = result.Where(x => x.Value == track).Select(x => x.Key).Concat(remaining.Where(x => x.Track == track)).ToArray();
                return group.All(x => others.All(y => !IsOverlapping(GetResult(x), GetPosition(y)) || CanFade(x, y))
                        && placed.All(y => !IsOverlapping(GetResult(x), GetResult(y)) || GetOrigin(x).Track == GetOrigin(y).Track))
                    && ClipTrack.IsPossible(group.Concat(placed).Concat(others).Select(GetResult).Select(x => (x.Start, x.End)));
            }
            void Place(Layer[] group, VideoTrack track)
            {
                foreach (var sound in group) result.Add(sound, track);
            }

            // The ones that can stay come first, so that no other one takes their track
            var displaced = new List<(VideoTrack Home, Layer[] Group)>();
            foreach (var group in sounds.GroupBy(x => GetOrigin(x).Track))
            {
                if (IsFree([.. group], group.Key)) Place([.. group], group.Key);
                else displaced.Add((group.Key, [.. group]));
            }
            foreach (var (home, group) in displaced)
            {
                // It has to stay audible, or silent
                var track = Tracks.Where(x => x.IsAudio && x != home && x.IsVisible == home.IsVisible).OrderBy(addedTracks.Contains).FirstOrDefault(x => IsFree(group, x));
                if (track is null)
                {
                    addedTracks.Add(track = CreateTrack(TrackKind.Audio));
                    track.IsVisible = home.IsVisible;
                }
                Place(group, track);
            }
            return result;
        }

        /// <returns>null if the track does not take part, or if a part of the group begins before the clip, picture and sound would not be synchronous anymore</returns>
        public RippleTrim? CreateRippleTrim(Layer clip, bool isStart)
        {
            var trimmed = GetTrimmed(clip, isStart);
            if (!trimmed.Any(x => x.Track!.IsRippling)) return null;
            if (isStart && AddGroups([clip]).Any(x => x.Start < clip.Start && x.End > clip.Start)) return null;
            var maximum = trimmed.Min(x => isStart ? GetSourceStart(x)
                : Math.Min(Project.MaximumLength - x.End, GetSourceLength(x) is int length ? length - GetSourceStart(x) - (x.End - x.Start) : int.MaxValue));
            return new RippleTrim(Project, clip, isStart, trimmed, -Project.MaximumLength, Math.Min(maximum, Project.MaximumLength), CutStart);
        }

        public void Trim(RippleTrim trim, int frame)
        {
            trim.MoveTo(frame);
            document.Notify(Change.Values);
        }

        /// <summary>Changes the visible part, what is shown stays at its time. The others of the group that begin or end at the same time follow.</summary>
        /// <param name="trimmed">See <see cref="GetTrimmed"/>. During a drag it has to stay the same, otherwise clips would be added whose ends are reached.</param>
        public void Trim(Layer clip, int? start = null, int? end = null, IReadOnlySet<Layer>? trimmed = null)
        {
            if (start is int s)
            {
                var clips = trimmed ?? GetTrimmed(clip, isStart: true);
                var minimum = clips.Max(GetMinimumStart);
                s = Math.Clamp(s, minimum, Math.Max(minimum, clips.Min(x => Video.GetStartRange(x).Maximum)));
                foreach (var other in clips) CutStart(other, s);
            }
            if (end is int e)
            {
                var clips = trimmed ?? GetTrimmed(clip, isStart: false);
                var minimum = clips.Max(x => Video.GetEndRange(x).Minimum);
                e = Math.Clamp(e, minimum, Math.Max(minimum, clips.Min(GetMaximumEnd)));
                foreach (var other in clips) other.End = e;
            }
            document.Notify(Change.Values);
        }

        /// <returns>The clip and the others of its group that begin or end at the same time</returns>
        public IReadOnlySet<Layer> GetTrimmed(Layer clip, bool isStart) => AddGroups([clip]).Where(x => isStart ? x.Start == clip.Start : x.End == clip.End).ToHashSet();

        /// <summary>Changes the part of the file or graphic that is shown. The picture and the sound of a video stay synchronous.</summary>
        /// <param name="value">In seconds</param>
        public void SetSourceStart(Layer clip, float value)
        {
            if (clip.Element is not ITimedElement element) return;
            double GetOrigin(Layer x) => ((ITimedElement)x.Element).SourceStart - x.Start / (double)Project.Fps;
            var origin = GetOrigin(clip);
            var synchronous = AddGroups([clip]).Where(x => x != clip && x.Element is ITimedElement && GetFile(clip) is MediaFile file && GetFile(x) == file
                && x.Start < clip.End && x.End > clip.Start && Math.Abs(GetOrigin(x) - origin) < 0.5 / Project.Fps).Select(x => (ITimedElement)x.Element).ToArray();

            var offset = Math.Max(value - element.SourceStart, -synchronous.Append(element).Min(x => x.SourceStart));
            foreach (var other in synchronous) other.SourceStart += offset;
            element.SourceStart += offset;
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

        // The parts would cover each other completely, or the fade would have to begin in the middle
        private bool IsFading(Layer clip, int frame) => frame < GetFade(clip).First || frame > GetFade(clip).Last || GetClips(clip.Track!)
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
                // Only the outer ends fade
                second.Fade = clip.FadeOut = Easing.Linear;
                second.FadeInLength = clip.FadeOutLength = 0;
                clip.End = frame;
                Video.Layers.Add(second);
            }
            // What follows belongs to the second part
            foreach (var (group, newGroup) in copies.Where(x => x.Key.Group != 0).Select(x => (x.Key.Group, x.Value.Group)).Distinct().ToArray())
            {
                foreach (var clip in Video.Layers.Where(x => x.Group == group && x.Start >= frame)) clip.Group = newGroup;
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
            if (IsRippling) Ripple.Delete(Project, selection);
            else Video.Layers.RemoveAll(selection.Contains);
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

        /// <inheritdoc cref="VideoTrack.IsRippling"/>
        public void ToggleRippling(VideoTrack track)
        {
            track.IsRippling = !track.IsRippling;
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
