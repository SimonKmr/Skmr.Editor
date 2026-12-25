using Skmr.Editor.App.Files;
using Skmr.Editor.Data.Notes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Skmr.Editor.App.ViewModels
{
    /// <summary>
    /// The tags, markers and segments of all files. They are saved next to their file as soon as an edit is complete, and do not belong to the project.
    /// </summary>
    public class NotesViewModel
    {
        private const int MaximumUndoSteps = 200;

        /// <param name="State">Of the project at this time, to undo both in the right order</param>
        private record Step(string Path, FileNotes Notes, object State);

        private readonly DocumentViewModel document;
        private readonly FilesViewModel files;
        private readonly Dictionary<string, FileNotes> known = new(FilesViewModel.PathComparer);
        private readonly List<Step> undoSteps = [];
        private readonly Stack<Step> redoSteps = [];
        private SourceFolder? folder;

        // Of the opened file, before the edit that is not complete yet
        private FileNotes committed = FileNotes.Empty;
        private int loads;
        private bool isEditing;

        /// <summary>null if notes can not be written to the opened file, for example because it is the script of the project</summary>
        public string? Path { get; private set; }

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

        public NotesViewModel(DocumentViewModel document, FilesViewModel files)
        {
            (this.document, this.files) = (document, files);
            files.OpenedChanged += Open;
            // Another program can have changed them
            files.OpenedAgain += Open;
            files.ListChanged += () => Load(files.ProjectFiles.Select(x => x.Path));
            files.FolderChanged += () =>
            {
                if (files.Folder == folder) return;
                folder = files.Folder;
                // The ones of known files can have been deleted
                if (folder is not null) Load(folder.Notes.Concat(folder.Files.Select(x => x.Path).Where(known.ContainsKey)), isAgain: true);
                Open();
            };
            // What was undone before can not follow the new edit
            document.Committed += redoSteps.Clear;
        }

        /// <returns>What is saved, empty as long as it is loading</returns>
        public FileNotes Get(string path) => known.GetValueOrDefault(path, FileNotes.Empty);

        /// <summary>All tags of the project and the folder, the most frequent ones first</summary>
        public IReadOnlyList<string> AllTags => GetNames(known.Values.SelectMany(x => x.Tags));

        /// <returns>The tags of these files, the most frequent ones first</returns>
        public IReadOnlyList<string> GetTags(IEnumerable<string> paths) => GetNames(paths.Distinct(FilesViewModel.PathComparer).SelectMany(x => Get(x).Tags));

        /// <summary>The names of all markers or segments, the most frequent ones first</summary>
        public IReadOnlyList<string> GetAllNames(bool isSegment) => GetNames(known.Values.SelectMany(x => x.Times).Where(x => x.IsSegment == isSegment).Select(x => x.Name));

        private static string[] GetNames(IEnumerable<string> names)
            => [.. names.Where(x => x != "").GroupBy(x => x, FileNotes.NameComparer).OrderByDescending(x => x.Count()).ThenBy(x => x.Key, FileNotes.NameComparer).Select(x => x.Key)];

        #region Loading

        private async void Load(IEnumerable<string> paths, bool isAgain = false)
        {
            var missing = paths.Where(x => x != "" && (isAgain || !known.ContainsKey(x))).Distinct(FilesViewModel.PathComparer).ToArray();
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
            document.CompleteInput();
            Selected = note;
            isEditing = false;
            SelectionChanged?.Invoke();
        }

        /// <summary>Shows or hides everything about the selected one that can be changed.</summary>
        public void SetEditing(bool isEditing)
        {
            if (IsEditing == isEditing) return;
            document.CompleteInput();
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

        public void AddSegment(TimeSpan start, TimeSpan end) => Add(new TimeNote(start, end, "Segment", NoteColor.Green));

        private void Add(TimeNote note)
        {
            if (!CanEdit) return;
            document.CompleteInput();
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
            document.CompleteInput();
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
            document.Commit();
            undoSteps.Add(new Step(Path, committed, document.State));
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
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                error = "The notes could not be saved: " + e.Message;
            }
            SetKnown(Path!, Opened);
            if (error == Error) return;
            Error = error;
            OpenedChanged?.Invoke();
        }

        /// <summary>The last edit was one of the notes, and not one of the project.</summary>
        public bool CanUndo => undoSteps.Count > 0 && undoSteps[^1].State == document.State;
        public bool CanRedo => redoSteps.Count > 0 && redoSteps.Peek().State == document.State;

        public void Undo()
        {
            var step = undoSteps[^1];
            undoSteps.RemoveAt(undoSteps.Count - 1);
            if (Restore(step) is { } other) redoSteps.Push(other);
        }

        public void Redo()
        {
            if (Restore(redoSteps.Pop()) is { } other) undoSteps.Add(other);
        }

        /// <returns>The opposite step, null if it was not possible</returns>
        private Step? Restore(Step step)
        {
            if (!FilesViewModel.PathComparer.Equals(step.Path, Path))
            {
                // Otherwise nothing would seem to happen
                files.Open(files.ProjectFiles.Concat(files.Folder?.Files ?? []).FirstOrDefault(x => FilesViewModel.PathComparer.Equals(x.Path, step.Path)) ?? new SourceFile(step.Path, "", FileKinds.Get(step.Path)));
            }
            var (current, error) = Read(step.Path);
            if (error is not null) return null;
            // It does not have to be loaded anymore
            loads++;
            CanEdit = true;
            Selected = null;
            Set(step.Notes);
            Save();
            return new Step(step.Path, current, step.State);
        }

        #endregion
    }
}
