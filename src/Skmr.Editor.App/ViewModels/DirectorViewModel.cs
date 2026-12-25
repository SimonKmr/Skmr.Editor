using Avalonia.Threading;
using Skmr.Editor.App.Directing;
using Skmr.Editor.App.Files;
using Skmr.Editor.App.Models;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.MotionGraphics.Elements;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.ViewModels
{
    /// <summary>
    /// Plans what is shown while the script is spoken, and always shows an example of the resulting video. The video of the project only changes with <see cref="CreateVideo"/>.
    /// </summary>
    public class DirectorViewModel
    {
        private readonly DocumentViewModel document;
        private readonly ScriptBlocksViewModel blocks;
        private readonly FilesViewModel files;
        private readonly MediaViewModel media;
        private readonly VideosViewModel videos;
        private readonly NotesViewModel notes;
        private readonly DispatcherTimer update;
        private IReadOnlyDictionary<Layer, PlanPlace> places = new Dictionary<Layer, PlanPlace>();
        private Dictionary<string, double?> lengths = [];
        private int selectedPassage;
        private int selectedColumn;
        private Layer? selectedClip;
        private bool isActive;

        // An example is only created for the last one of several changes
        private const int UpdateDelay = 120;

        private Project Project => document.Project;
        private Plan Plan => Project.Plan;

        public IReadOnlyList<PlanPassage> Passages { get; private set; } = [];
        public IReadOnlyList<PlanColumn> Columns => Plan.Columns;
        public PlanSettings Settings => Plan.Settings;

        public PlanPassage? SelectedPassage => Passages.ElementAtOrDefault(selectedPassage);

        /// <summary>null if only the passage is selected</summary>
        public PlanColumn? SelectedColumn => Columns.FirstOrDefault(x => x.Id == selectedColumn);

        /// <summary>A copy of the project with the video as it would be created</summary>
        public DocumentViewModel Example { get; } = new();
        public PlaybackViewModel Playback { get; }

        /// <summary>The clips of the example, only to show them</summary>
        public ClipsViewModel Clips { get; }

        /// <summary>Of the example</summary>
        public Layer? SelectedClip => selectedClip;

        public GraphicPictures Pictures { get; }

        /// <summary>Decide which parts of the videos can fill gaps</summary>
        public RulesViewModel Rules { get; }

        /// <summary>The passages, the contents, the settings or the selection changed</summary>
        public event Action? Changed;

        /// <summary>The example or its selected clip changed</summary>
        public event Action? ExampleChanged;

        public DirectorViewModel(DocumentViewModel document, ScriptBlocksViewModel blocks, FilesViewModel files, MediaViewModel media, VideosViewModel videos, NotesViewModel notes)
        {
            (this.document, this.blocks, this.files, this.media, this.videos, this.notes) = (document, blocks, files, media, videos, notes);
            Playback = new(Example);
            Clips = new(Example, new LayersViewModel(Example), Playback, media, blocks, notes);
            Pictures = new(document);
            Rules = new(document, videos, notes);
            update = new DispatcherTimer(TimeSpan.FromMilliseconds(UpdateDelay), DispatcherPriority.Background, (_, _) => UpdateExample());
            update.Stop();

            document.Opened += () => (selectedPassage, selectedColumn, selectedClip) = (0, 0, null);
            document.Changed += change =>
            {
                if (isActive && (change & (Change.Values | Change.Structure)) != 0) Refresh();
            };
            media.Changed += () =>
            {
                // Pictures and waveforms do not change the video
                if (isActive && lengths.Any(x => x.Value != GetLength(x.Key))) RequestUpdate();
            };
            notes.Changed += () =>
            {
                // The names of segments and the markers
                if (isActive) Changed?.Invoke();
                if (isActive) ExampleChanged?.Invoke();
            };
            Rules.ResultsChanged += () =>
            {
                if (isActive) RequestUpdate();
            };
        }

        /// <summary>Whether the area is open</summary>
        public bool IsActive
        {
            get => isActive;
            set
            {
                if (value == isActive) return;
                isActive = value;
                if (value)
                {
                    media.Retry();
                    Refresh();
                    return;
                }
                update.Stop();
                Stop();
            }
        }

        /// <summary>Stops the example.</summary>
        public void Stop()
        {
            if (Playback.IsPlaying) Playback.TogglePlaying();
        }

        private void Refresh()
        {
            Passages = PlanPassage.Create(blocks.GetProjectItems(), Project);
            selectedPassage = Math.Clamp(selectedPassage, 0, Math.Max(0, Passages.Count - 1));
            Pictures.Update();
            Changed?.Invoke();
            RequestUpdate();
        }

        private void RequestUpdate()
        {
            update.Stop();
            update.Start();
        }

        #region Contents

        /// <param name="isAutomatic">Nothing was chosen, it comes from the script</param>
        /// <returns>One after the other, empty if there is nothing</returns>
        public IReadOnlyList<PlanContent> GetContents(PlanPassage passage, PlanColumn column, out bool isAutomatic)
        {
            isAutomatic = false;
            if (passage.Entry?.Contents.TryGetValue(column.Id, out var content) == true) return content.Kind == PlanContentKind.Nothing ? [] : [content];
            isAutomatic = true;
            // The other columns are only for special things
            if (Columns.FirstOrDefault(x => x.Kind == column.Kind)?.Id != column.Id) return [];
            if (column.Kind == PlanColumnKind.Graphic)
            {
                return [.. from item in passage.Items.OfType<GraphicItem>()
                           let template = blocks.GetTemplate(item)
                           where template is not null && IsUsed(PlanMaterial.GetGraphic(template.Name))
                           let shown = item.CreateContent()
                           select new PlanContent(PlanContentKind.Graphic, template.Name, shown.Text, shown.Picture)];
            }
            var linked = passage.Items.OfType<FileItem>().Where(x => x.Kind == FileKind.Video && IsUsed(x.Path)).Select(x => CreateFile(x.Path)).ToArray();
            if (linked.Length > 0) return linked;
            return passage.Take?.Video is not null && IsUsed(PlanMaterial.Webcam) ? [new(PlanContentKind.Webcam)] : [];
        }

        /// <summary>Begins where something can be seen in the video</summary>
        public PlanContent CreateFile(string path) => new(PlanContentKind.File, path, Start: FileKinds.Get(path) == FileKind.Video ? GetShots(path).FirstOrDefault()?.Start ?? 0 : 0);

        public static PlanContent CreateSegment(string path, TimeNote segment) => new(PlanContentKind.File, path, Start: segment.Start.TotalSeconds, End: segment.End?.TotalSeconds);

        /// <returns>null if it was chosen as a whole file, or if the segment was changed since then</returns>
        public TimeNote? FindSegment(PlanContent content) => content.End is null ? null : notes.Get(content.Source).Times.FirstOrDefault(x => x.IsSegment && CreateSegment(content.Source, x) == content);

        /// <summary>With the heading of the passage, or the one of the part to which it belongs</summary>
        public PlanContent CreateGraphic(string template, PlanPassage passage)
        {
            var heading = Passages.TakeWhile(x => x.Number <= passage.Number).SelectMany(x => x.Items).OfType<HeadingItem>().LastOrDefault();
            var picture = passage.Items.OfType<PictureItem>().FirstOrDefault()?.Path ?? files.CollectionFiles.FirstOrDefault(x => x.Kind == FileKind.Picture)?.Path ?? "";
            return new(PlanContentKind.Graphic, template, heading?.Text ?? template, picture);
        }

        /// <param name="content">null for the one from the script</param>
        /// <param name="isCompleted">false while the user is still changing it, for example by dragging</param>
        public void SetContent(PlanPassage passage, PlanColumn column, PlanContent? content, bool isCompleted = true)
        {
            // Can belong to a passage that was changed since then
            if (Passages.ElementAtOrDefault(passage.Number - 1) is not PlanPassage current || Columns.All(x => x.Id != column.Id)) return;
            var entry = current.Entry;
            if (entry is null)
            {
                if (content is null) return;
                Plan.Entries.Add(entry = new PlanEntry(current.Text));
            }
            (entry.Text, entry.Passage) = (current.Text, current.Number);
            if (content is null) entry.Contents.Remove(column.Id);
            else entry.Contents[column.Id] = content;
            if (entry.Contents.Count == 0) Plan.Entries.Remove(entry);
            Complete(isCompleted);
        }

        private void Complete(bool isCompleted)
        {
            if (isCompleted) document.Commit();
            document.Notify(isCompleted ? Change.Structure : Change.Values);
        }

        /// <summary>Completes a change that was made in several steps.</summary>
        public void CompleteEdit() => Complete(true);

        #endregion

        #region Plan

        public void AddColumn(PlanColumnKind kind)
        {
            var name = kind == PlanColumnKind.Graphic ? "Motion graphic" : "Picture";
            for (int i = 2; Columns.Any(x => x.Name == name); i++) name = $"{(kind == PlanColumnKind.Graphic ? "Motion graphic" : "Picture")} {i}";
            Plan.AddColumn(name, kind);
            Complete(true);
        }

        public void RemoveColumn(PlanColumn column)
        {
            if (Plan.Columns.RemoveAll(x => x.Id == column.Id) == 0) return;
            foreach (var entry in Plan.Entries.ToArray())
            {
                entry.Contents.Remove(column.Id);
                if (entry.Contents.Count == 0) Plan.Entries.Remove(entry);
            }
            Complete(true);
        }

        public void RenameColumn(PlanColumn column, string name)
        {
            // Undo creates the columns again
            if (name.Trim() is not { Length: > 0 } trimmed || Columns.FirstOrDefault(x => x.Id == column.Id) is not { } current || trimmed == current.Name) return;
            current.Name = trimmed;
            Complete(true);
        }

        /// <summary>Columns at the left side cover the other ones.</summary>
        public void MoveColumn(PlanColumn column, int offset)
        {
            var index = Plan.Columns.FindIndex(x => x.Id == column.Id);
            if (index < 0 || index + offset < 0 || index + offset >= Plan.Columns.Count) return;
            column = Plan.Columns[index];
            Plan.Columns.RemoveAt(index);
            Plan.Columns.Insert(index + offset, column);
            Complete(true);
        }

        /// <param name="isCompleted">false while the user is still dragging</param>
        public void SetSettings(PlanSettings settings, bool isCompleted = true)
        {
            Plan.Settings = settings;
            Complete(isCompleted);
        }

        /// <param name="material">See <see cref="PlanMaterial"/></param>
        public bool IsUsed(string material) => !Plan.Unused.Contains(material);

        public void SetUsed(string material, bool isUsed)
        {
            if (isUsed ? !Plan.Unused.Remove(material) : !Plan.Unused.Add(material)) return;
            Complete(true);
        }

        #endregion

        #region Selection

        /// <param name="column">null for the whole passage</param>
        public void Select(PlanPassage passage, PlanColumn? column)
        {
            Playback.GoTo(FindClips(passage.Number - 1, null).Select(x => x.Start).DefaultIfEmpty(Playback.CurrentFrame).Min());
            SelectClip(FindClips(passage.Number - 1, column).FirstOrDefault(), passage.Number - 1, column);
        }

        public void SelectClip(Layer clip)
        {
            if (places.TryGetValue(clip, out var place)) SelectClip(clip, place.Column is null && !IsVoice(clip) ? selectedPassage : place.Passage, place.Column);
        }

        private void SelectClip(Layer? clip, int passage, PlanColumn? column)
        {
            (selectedClip, selectedPassage, selectedColumn) = (clip, passage, column?.Id ?? 0);
            Changed?.Invoke();
            ExampleChanged?.Invoke();
        }

        private bool IsVoice(Layer clip) => places[clip] is { Column: null, IsChosen: true };

        private IEnumerable<Layer> FindClips(int passage, PlanColumn? column) => places.Where(x => x.Value.Passage == passage
            && (column is null ? x.Value.Column is not null || x.Value.IsChosen : x.Value.Column?.Id == column.Id)).Select(x => x.Key).OrderBy(x => x.Start);

        /// <summary>The video that fills a gap at the beginning of a passage, null if there is none</summary>
        public Video? GetFilling(PlanPassage passage, PlanColumn column)
            => FindClips(passage.Number - 1, column).FirstOrDefault(x => !places[x].IsChosen)?.Element as Video;

        /// <summary>The place of a clip of the example</summary>
        public PlanPlace? GetPlace(Layer clip) => places.GetValueOrDefault(clip);

        /// <summary>The video that the selected clip shows, null if it is something else</summary>
        public VideoViewModel? SelectedVideo => selectedClip?.Element is Video video ? videos.Videos.FirstOrDefault(x => FilesViewModel.PathComparer.Equals(x.Path, video.VideoPath)) : null;

        /// <summary>The clip shows the webcam of the take</summary>
        public bool IsWebcam(Layer clip) => places.TryGetValue(clip, out var place) && place is { Column: not null, IsChosen: true } && place.Passage < Passages.Count
            && GetContents(Passages[place.Passage], place.Column, out _) is [{ Kind: PlanContentKind.Webcam }];

        /// <summary>
        /// Another part of the video can be chosen for the selected clip. Not for the webcam, which has to fit to the voice,
        /// and not for clips that only follow the first one of their passage.
        /// </summary>
        public bool CanChoosePart
        {
            get
            {
                if (SelectedVideo is null || !places.TryGetValue(selectedClip!, out var place) || place.Column is null || place.Passage >= Passages.Count) return false;
                if (FindClips(place.Passage, place.Column).First() != selectedClip) return false;
                return GetContents(Passages[place.Passage], place.Column, out _) is [] or [{ Kind: PlanContentKind.File }];
            }
        }

        #endregion

        #region Example

        /// <returns>The usable parts of a video, everything if it was not analyzed or there are no rules</returns>
        public IReadOnlyList<Shot> GetShots(string path)
        {
            if (GetLength(path) is not double length) return [];
            if (videos.Videos.FirstOrDefault(x => FilesViewModel.PathComparer.Equals(x.Path, path)) is not { } video || Rules.Get(video) is not { HasScenes: true } rules) return [new(0, length)];
            return [.. rules.Shots.Select(x => x with { End = Math.Min(x.End, length) }).Where(x => x.Length >= FootageVideo.MinimumLength)];
        }

        private double? GetLength(string path) => media.Get(path) is { Error: null, Duration: TimeSpan duration } ? duration.TotalSeconds : null;

        private DirectorInput CreateInput()
        {
            lengths = [];
            double? GetKnownLength(string path) => lengths.TryGetValue(path, out var length) ? length : lengths[path] = GetLength(path);
            string[] Find(FileKind kind) => [.. files.CollectionFiles.Where(x => x.Kind == kind && IsUsed(x.Path)).Select(x => x.Path)];
            // The ones whose length is not known yet follow later
            var footage = Find(FileKind.Video).Where(x => GetKnownLength(x) >= FootageVideo.MinimumLength).Select(x => new FootageVideo(x, GetShots(x))).Where(x => x.Shots.Count > 0).ToArray();
            var music = Find(FileKind.Audio);
            foreach (var path in music) GetKnownLength(path);
            return new(Passages, GetExampleContents, GetKnownLength, footage, music, IsUsed(PlanMaterial.Voice));
        }

        // Gaps must not be filled where the user wants to have nothing
        private IReadOnlyList<PlanContent> GetExampleContents(PlanPassage passage, PlanColumn column)
            => GetContents(passage, column, out var isAutomatic) is var contents && contents.Count == 0 && !isAutomatic ? [new(PlanContentKind.Nothing)] : contents;

        private void UpdateExample()
        {
            update.Stop();
            if (!isActive) return;
            var old = selectedClip is not null && places.TryGetValue(selectedClip, out var found) ? found : null;
            var index = old is null ? 0 : FindSame(old).TakeWhile(x => x != selectedClip).Count();
            var frame = Playback.CurrentFrame;
            var isPlaying = Playback.IsPlaying;

            // Its takes and files are only read
            var copy = Project.Load(Project.Save());
            places = VideoDirector.Create(copy, CreateInput());
            Example.Open(copy, null);
            Playback.GoTo(frame);
            if (isPlaying) Playback.TogglePlaying();
            var same = old is null ? [] : FindSame(old).ToArray();
            selectedClip = same.ElementAtOrDefault(Math.Min(index, same.Length - 1)) ?? (SelectedColumn is { } column ? FindClips(selectedPassage, column).FirstOrDefault() : null);
            ExampleChanged?.Invoke();
        }

        private IEnumerable<Layer> FindSame(PlanPlace place) => places.Where(x => x.Value.Passage == place.Passage && x.Value.Column?.Id == place.Column?.Id && (place.Column is not null || x.Value.IsChosen == place.IsChosen))
            .Select(x => x.Key).OrderBy(x => x.Start);

        /// <summary>false if there is nothing to show</summary>
        public bool CanCreateVideo => Passages.Count > 0;

        /// <summary>Replaces the video of the project, as a single step.</summary>
        public void CreateVideo()
        {
            if (!CanCreateVideo) return;
            document.CompleteInput();
            VideoDirector.Create(Project, CreateInput());
            document.Commit();
            document.Notify(Change.All);
        }

        #endregion
    }
}
