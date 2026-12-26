using Skmr.Editor.Data.Notes;
using Skmr.Editor.Material.Files;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.ViewModels
{
    /// <summary>
    /// The tags, markers and segments of all files. They are saved next to their file as soon as an edit is complete, and do not belong to the collection.
    /// </summary>
    public class NotesViewModel
    {
        private const int MaximumUndoSteps = 200;

        /// <param name="Version">Of the program at this time, to undo both in the right order</param>
        private record Step(string Path, FileNotes Notes, int Version);

        private readonly IEditHistory history;
        private readonly FilesViewModel files;
        private readonly Dictionary<string, FileNotes> known = new(FilesViewModel.PathComparer);

        // They could not be written and are only in the memory
        private readonly HashSet<string> unsaved = new(FilesViewModel.PathComparer);
        private readonly List<Step> undoSteps = [];
        private readonly Stack<Step> redoSteps = [];
        private SourceFolder? folder;

        // Of the opened file, before the edit that is not complete yet
        private FileNotes committed = FileNotes.Empty;
        private int loads;
        private bool isEditing;
        private bool isOutdated;

        /// <summary>null if notes can not be written to the opened file, for example because it is not a file</summary>
        public string? Path { get; private set; }

        /// <summary>Only files with a length can have markers and segments</summary>
        public bool HasTimeline => Path is not null && files.Opened?.Kind is FileKind.Video or FileKind.Audio;

        /// <summary>Of the opened file</summary>
        public FileNotes Opened { get; private set; } = FileNotes.Empty;

        /// <summary>false while they are loading, or if the file with them is damaged</summary>
        public bool CanEdit { get; private set; }

        /// <summary>Why they can not be read or saved, null without problems</summary>
        public string? Error { get; private set; }

        /// <summary>One of the opened file, always the same object as in its list</summary>
        public TimeNote? Selected { get; private set; }

        /// <summary>The name, color and text of the selected one are shown to be changed</summary>
        public bool IsEditing => isEditing && Selected is not null;

        /// <summary>Where the next segment begins, null if none was begun</summary>
        public TimeSpan? Begin { get; private set; }

        /// <summary>The opened file or its notes changed</summary>
        public event Action? OpenedChanged;

        /// <summary><see cref="Selected"/> changed, or only its values</summary>
        public event Action? SelectionChanged;

        /// <summary>A marker or segment was added</summary>
        public event Action? Added;

        /// <summary>The name of the selected one shall be typed now</summary>
        public event Action? NameRequested;

        /// <summary>The playhead shall move there</summary>
        public event Action<TimeSpan>? TimeRequested;

        /// <summary>The saved notes of any file changed</summary>
        public event Action? Changed;

        public NotesViewModel(IEditHistory history, FilesViewModel files)
        {
            (this.history, this.files) = (history, files);
            files.OpenedChanged += Open;
            // Another program can have changed them
            files.OpenedAgain += Open;
            files.ListChanged += LoadList;
            files.CollectionOpened += () =>
            {
                isOutdated = true;
                undoSteps.Clear();
                redoSteps.Clear();
            };
            files.FolderChanged += () =>
            {
                if (files.Folder == folder) return;
                folder = files.Folder;
                // The ones of known files can have been deleted
                if (folder is not null) Load(folder.Notes.Concat(folder.Files.Select(x => x.Path).Where(known.ContainsKey)), isAgain: true);
                Open();
            };
            history.Committed += () =>
            {
                // What was undone before can not follow the new edit
                redoSteps.Clear();
                // The program undid the state in which these were made, and it can not return to it. They are older than the new edit.
                // All of them have to be checked, because the version can also become lower from one step to the next.
                for (int i = 0; i < undoSteps.Count; i++)
                {
                    if (undoSteps[i].Version >= history.Version) undoSteps[i] = undoSteps[i] with { Version = history.Version - 1 };
                }
            };
        }

        /// <returns>What is saved, empty as long as it is loading</returns>
        public FileNotes Get(string path) => known.GetValueOrDefault(path, FileNotes.Empty);

        /// <summary>All tags of the collection and the folder, the most frequent ones first</summary>
        public IReadOnlyList<string> AllTags => GetNames(known.Values.SelectMany(x => x.Tags));

        /// <returns>The tags of these files, the most frequent ones first</returns>
        public IReadOnlyList<string> GetTags(IEnumerable<string> paths) => GetNames(paths.Distinct(FilesViewModel.PathComparer).SelectMany(x => Get(x).Tags));

        /// <summary>The names of all markers or segments, the most frequent ones first</summary>
        public IReadOnlyList<string> GetAllNames(bool isSegment) => GetNames(known.Values.SelectMany(x => x.Times).Where(x => x.IsSegment == isSegment).Select(x => x.Name));

        private static string[] GetNames(IEnumerable<string> names)
            => [.. names.Where(x => x != "").GroupBy(x => x, FileNotes.NameComparer).OrderByDescending(x => x.Count()).ThenBy(x => x.Key, FileNotes.NameComparer).Select(x => x.Key)];

        #region Loading

        private void LoadList()
        {
            var paths = files.CollectionFiles.Select(x => x.Path).ToArray();
            if (!isOutdated)
            {
                Load(paths);
                return;
            }

            // Another program can have changed all of them since the previous collection was opened
            isOutdated = false;
            var used = paths.Concat(known.Keys.Where(x => folder?.Contains(x) == true)).ToHashSet(FilesViewModel.PathComparer);
            var removed = known.Keys.Where(x => !used.Contains(x) && !unsaved.Contains(x)).ToArray();
            foreach (var path in removed) known.Remove(path);
            if (removed.Length > 0) Changed?.Invoke();
            Load(used, isAgain: true);
        }

        /// <summary>Another program can have changed all of them. What is typed at the moment is kept.</summary>
        public void Reload()
        {
            Load(known.Keys.Where(x => !FilesViewModel.PathComparer.Equals(x, Path)), isAgain: true);
            Open();
        }

        private async void Load(IEnumerable<string> paths, bool isAgain = false)
        {
            var missing = paths.Where(x => x != "" && !unsaved.Contains(x) && (isAgain || !known.ContainsKey(x))).Distinct(FilesViewModel.PathComparer).ToArray();
            if (missing.Length == 0) return;
            foreach (var path in missing) known.TryAdd(path, FileNotes.Empty);
            var before = missing.ToDictionary(x => x, Get, FilesViewModel.PathComparer);
            var loaded = await Task.Run(() => missing.Select(x => (Path: x, Read(x).Notes)).ToArray());
            var isChanged = false;
            foreach (var (path, notes) in loaded)
            {
                // Edited in the meantime
                if (Get(path) != before[path] || notes.IsEmpty && before[path].IsEmpty) continue;
                known[path] = notes;
                isChanged = true;
            }
            if (isChanged) Changed?.Invoke();
        }

        private static (FileNotes Notes, string? Error) Read(string path)
        {
            try
            {
                return (FileNotes.Load(path), null);
            }
            catch (JsonException)
            {
                return (FileNotes.Empty, $"{System.IO.Path.GetFileName(FileNotes.GetPath(path))} is damaged. Repair or delete it to write new notes");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return (FileNotes.Empty, "The notes can not be read: " + e.Message);
            }
        }

        private async void Open()
        {
            var load = ++loads;
            var path = files.Opened?.Path is { Length: > 0 } opened ? opened : null;
            if (path != Path)
            {
                (Path, Opened, Selected, Begin, Error, CanEdit) = (path, path is null ? FileNotes.Empty : Get(path), null, null, null, false);
                committed = Opened;
                OpenedChanged?.Invoke();
                SelectionChanged?.Invoke();
            }
            if (path is null) return;
            if (unsaved.Contains(path))
            {
                CanEdit = true;
                // Maybe it is possible now
                if (committed == Opened) Save();
                OpenedChanged?.Invoke();
                return;
            }

            var before = Opened;
            var (notes, error) = await Task.Run(() => Read(path));
            // Something else was opened, or it was edited in the meantime
            if (load != loads || Opened != before || committed != Opened) return;
            (Error, CanEdit) = (error, error is null);
            var index = Selected is null ? -1 : IndexOf(Selected);
            (Opened, committed) = (notes, notes);
            Selected = index >= 0 && index < notes.Times.Count ? notes.Times[index] : null;
            SetKnown(path, notes);
            OpenedChanged?.Invoke();
            SelectionChanged?.Invoke();
        }

        private void SetKnown(string path, FileNotes notes)
        {
            var old = Get(path);
            if (old.Tags.SequenceEqual(notes.Tags) && old.Times.SequenceEqual(notes.Times)) return;
            known[path] = notes;
            Changed?.Invoke();
        }

        #endregion

        #region Tags

        public void AddTag(string name)
        {
            name = name.Trim();
            if (!CanEdit || name == "" || Opened.Tags.Contains(name, FileNotes.NameComparer)) return;
            // Written like in the other files
            name = AllTags.FirstOrDefault(x => FileNotes.NameComparer.Equals(x, name)) ?? name;
            Set(Opened with { Tags = [.. Opened.Tags, name] });
            Commit();
        }

        public void RemoveTag(string name)
        {
            if (!CanEdit) return;
            Set(Opened with { Tags = [.. Opened.Tags.Where(x => x != name)] });
            Commit();
        }

        #endregion

        #region Markers and segments

        public void Select(TimeNote? note)
        {
            if (ReferenceEquals(note, Selected)) return;
            // It belongs to the previous one
            history.CompleteInput();
            Selected = note;
            isEditing = false;
            SelectionChanged?.Invoke();
        }

        /// <summary>Shows or hides everything about the selected one that can be changed.</summary>
        public void SetEditing(bool isEditing)
        {
            if (IsEditing == isEditing) return;
            history.CompleteInput();
            this.isEditing = isEditing;
            SelectionChanged?.Invoke();
        }

        public void EditName()
        {
            SetEditing(true);
            NameRequested?.Invoke();
        }

        public void GoTo(TimeNote note) => TimeRequested?.Invoke(note.Start);

        public void AddMarker(TimeSpan time) => Add(new TimeNote(time, null, "Marker", NoteColor.Orange));

        /// <summary>The user marks the beginning of a segment, <see cref="EndSegment"/> adds it.</summary>
        public void BeginSegment(TimeSpan time)
        {
            if (!CanEdit) return;
            Begin = time;
            OpenedChanged?.Invoke();
        }

        /// <summary>Without a beginning it starts with the file. Both can be in any order.</summary>
        public void EndSegment(TimeSpan time)
        {
            var begin = Begin ?? TimeSpan.Zero;
            if (!CanEdit || begin == time) return;
            Begin = null;
            AddSegment(begin < time ? begin : time, begin < time ? time : begin);
        }

        /// <summary>Nothing happens if the end is not after the start.</summary>
        public void AddSegment(TimeSpan start, TimeSpan end)
        {
            if (end > start) Add(new TimeNote(start, end, "Segment", NoteColor.Green));
        }

        private void Add(TimeNote note)
        {
            if (!CanEdit) return;
            history.CompleteInput();
            Selected = note;
            isEditing = false;
            Set(Opened with { Times = Sort(Opened.Times.Append(note)) });
            Commit();
            Added?.Invoke();
        }

        /// <summary>Shown immediately, but only saved with <see cref="Commit"/>.</summary>
        /// <returns>The new object</returns>
        public TimeNote Change(TimeNote note, TimeNote changed)
        {
            if (!CanEdit || changed == note || IndexOf(note) < 0) return note;
            if (ReferenceEquals(Selected, note)) Selected = changed;
            Set(Opened with { Times = Sort(Opened.Times.Select(x => ReferenceEquals(x, note) ? changed : x)) });
            return changed;
        }

        /// <summary>One that has the same name as others also gets their color.</summary>
        public void Rename(TimeNote note, string name)
        {
            name = name.Trim();
            if (name == "" || name == note.Name) return;
            var same = known.Where(x => !FilesViewModel.PathComparer.Equals(x.Key, Path)).Select(x => x.Value).Prepend(Opened).SelectMany(x => x.Times)
                .FirstOrDefault(x => x.IsSegment == note.IsSegment && !ReferenceEquals(x, note) && FileNotes.NameComparer.Equals(x.Name, name));
            Change(note, note with { Name = same?.Name ?? name, Color = same?.Color ?? note.Color });
            Commit();
        }

        public void Delete(TimeNote note)
        {
            if (!CanEdit || IndexOf(note) < 0) return;
            // Completing the input replaces the selected one
            var isSelected = ReferenceEquals(Selected, note);
            history.CompleteInput();
            if (isSelected) (note, Selected) = (Selected!, null);
            Set(Opened with { Times = [.. Opened.Times.Where(x => !ReferenceEquals(x, note))] });
            Commit();
        }

        private int IndexOf(TimeNote note)
        {
            for (int i = 0; i < Opened.Times.Count; i++)
            {
                if (ReferenceEquals(Opened.Times[i], note)) return i;
            }
            return -1;
        }

        private static TimeNote[] Sort(IEnumerable<TimeNote> notes) => [.. notes.OrderBy(x => x.Start)];

        #endregion

        #region Saving and undo

        private void Set(FileNotes notes)
        {
            Opened = notes;
            OpenedChanged?.Invoke();
            SelectionChanged?.Invoke();
        }

        /// <summary>Completes an edit and saves it.</summary>
        public void Commit()
        {
            if (Path is null || committed == Opened) return;
            // For example moved back again
            if (committed.Tags.SequenceEqual(Opened.Tags) && committed.Times.SequenceEqual(Opened.Times))
            {
                committed = Opened;
                return;
            }
            history.Commit();
            undoSteps.Add(new Step(Path, committed, history.Version));
            if (undoSteps.Count > MaximumUndoSteps) undoSteps.RemoveAt(0);
            redoSteps.Clear();
            Save();
        }

        private void Save()
        {
            committed = Opened;
            string? error = null;
            try
            {
                Opened.Save(Path!);
                unsaved.Remove(Path!);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                unsaved.Add(Path!);
                error = "The notes could not be saved: " + e.Message;
            }
            SetKnown(Path!, Opened);
            if (error == Error) return;
            Error = error;
            OpenedChanged?.Invoke();
        }

        /// <summary>The last edit was one of the notes, and not another one of the program.</summary>
        public bool CanUndo => undoSteps.Count > 0 && undoSteps[^1].Version >= history.Version;
        public bool CanRedo => redoSteps.Count > 0 && redoSteps.Peek().Version <= history.Version;

        public void Undo()
        {
            if (Restore(undoSteps[^1]) is not { } other) return;
            undoSteps.RemoveAt(undoSteps.Count - 1);
            redoSteps.Push(other);
        }

        public void Redo()
        {
            if (Restore(redoSteps.Peek()) is not { } other) return;
            redoSteps.Pop();
            undoSteps.Add(other);
        }

        /// <returns>The opposite step, null if it is not possible at the moment, <see cref="Error"/> has the reason</returns>
        private Step? Restore(Step step)
        {
            if (!FilesViewModel.PathComparer.Equals(step.Path, Path))
            {
                // Otherwise nothing would seem to happen
                files.Open(files.CollectionFiles.Concat(files.Folder?.Files ?? []).FirstOrDefault(x => FilesViewModel.PathComparer.Equals(x.Path, step.Path)) ?? new SourceFile(step.Path, "", FileKinds.Get(step.Path)));
            }
            var (current, error) = unsaved.Contains(step.Path) ? (Get(step.Path), null) : Read(step.Path);
            if (error is not null)
            {
                Error = error;
                OpenedChanged?.Invoke();
                return null;
            }
            // It does not have to be loaded anymore
            loads++;
            CanEdit = true;
            Selected = null;
            Set(step.Notes);
            Save();
            return new Step(step.Path, current, step.Version);
        }

        #endregion
    }
}
