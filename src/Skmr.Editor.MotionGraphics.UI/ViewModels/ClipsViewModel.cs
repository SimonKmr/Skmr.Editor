using Avalonia.Media.Imaging;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>
    /// The clips of the video and their tracks. A clip is a layer that belongs to a track, on which it never overlaps another one.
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

        #region Limits

        /// <returns>In frames, null if it is unlimited or not known yet</returns>
        private int? GetSourceLength(Layer clip) => clip.Element is Graphic graphic
            ? Project.FindTemplate(graphic.Composition)?.Length
            : GetFile(clip)?.Duration is TimeSpan duration ? Math.Max(1, (int)Math.Round(duration.TotalSeconds * Project.Fps)) : null;

        private int GetSourceStart(Layer clip) => clip.Element is ITimedElement timed ? (int)Math.Round(timed.SourceStart * Project.Fps) : int.MaxValue;

        /// <returns>The nearest place on the track that is long enough</returns>
        /// <param name="ignored">A clip that is moved</param>
        /// <param name="isForward">It can not be earlier</param>
        public int FindFree(VideoTrack track, int start, int length, Layer? ignored = null, bool isForward = false)
        {
            start = Math.Clamp(start, 0, Math.Max(0, Project.MaximumLength - length));
            var others = GetClips(track).Where(x => x != ignored).ToArray();
            return others.Select(x => x.End).Concat(others.Select(x => x.Start - length)).Append(start)
                .Where(x => x >= (isForward ? start : 0) && others.All(other => x >= other.End || x + length <= other.Start))
                .MinBy(x => Math.Abs((long)x - start));
        }

        public IEnumerable<int> GetSnapFrames(Layer? ignored)
            => Video.Layers.Where(x => x != ignored).SelectMany(x => new[] { x.Start, x.End }).Append(0).Append(playback.CurrentFrame);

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
            Place(clip, track, start);
            Complete(clip);
        }

        private void Place(Layer clip, VideoTrack? track, int start, bool isForward = false)
        {
            clip.Track = track ?? CreateTrack(GetKind(clip));
            clip.Shift(FindFree(clip.Track, start, clip.End - clip.Start, isForward: isForward) - clip.Start);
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
                Place(last, track, start, isForward: true);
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

        /// <summary>Moves the clip as close as possible to the place.</summary>
        /// <param name="track">Has to be suitable</param>
        public void Move(Layer clip, VideoTrack track, int start)
        {
            start = FindFree(track, start, clip.End - clip.Start, clip);
            if (track == clip.Track && start == clip.Start) return;
            clip.Track = track;
            clip.Shift(start - clip.Start);
            Video.SortClips();
            document.Notify(Change.Values);
        }

        /// <summary>Changes the visible part, what is shown stays at its time.</summary>
        public void Trim(Layer clip, int? start = null, int? end = null)
        {
            var others = GetClips(clip.Track!).Where(x => x != clip).ToArray();
            if (start is int s)
            {
                var minimum = others.Where(x => x.End <= clip.Start).Select(x => x.End).DefaultIfEmpty(0).Max();
                minimum = (int)Math.Max(minimum, (long)clip.Start - GetSourceStart(clip));
                s = Math.Clamp(s, minimum, clip.End - 1);
                CutStart(clip, s);
            }
            if (end is int e)
            {
                var maximum = others.Where(x => x.Start >= clip.End).Select(x => x.Start).DefaultIfEmpty(Project.MaximumLength).Min();
                if (GetSourceLength(clip) is int length) maximum = Math.Min(maximum, clip.Start + length - GetSourceStart(clip));
                clip.End = Math.Clamp(e, clip.Start + 1, Math.Max(maximum, clip.Start + 1));
            }
            document.Notify(Change.Values);
        }

        private void CutStart(Layer clip, int start)
        {
            if (clip.Element is ITimedElement timed) timed.SourceStart = Math.Max(0, timed.SourceStart + (start - clip.Start) / (float)Project.Fps);
            clip.Start = start;
        }

        /// <summary>Divides the selected clip at the playhead, or all clips there if none is selected.</summary>
        public void Split()
        {
            document.CompleteInput();
            var frame = playback.CurrentFrame;
            var clips = Video.Layers.Where(x => (Selected is null || x == Selected) && x.Start < frame && x.End > frame).ToArray();
            if (clips.Length == 0) return;

            Layer? selected = null;
            foreach (var clip in clips)
            {
                var second = Copy(clip);
                CutStart(second, frame);
                clip.End = frame;
                Video.Layers.Add(second);
                if (clip == Selected) selected = second;
            }
            Complete(selected);
        }

        private Layer Copy(Layer clip)
        {
            var result = Project.LoadLayer(Project.SaveLayer(clip));
            result.Track = clip.Track;
            return result;
        }

        /// <summary>The copy follows the clip.</summary>
        public void Duplicate()
        {
            if (Selected is not Layer clip) return;
            document.CompleteInput();
            var copy = Copy(clip);
            Place(copy, clip.Track, clip.End, isForward: true);
            Complete(copy);
        }

        public void Delete()
        {
            if (Selected is not Layer clip) return;
            document.CompleteInput();
            Video.Layers.Remove(clip);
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
