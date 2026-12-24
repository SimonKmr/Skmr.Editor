using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    [Flags]
    public enum Change
    {
        /// <summary>The playhead moved</summary>
        Frame = 1,
        /// <summary>Values, keyframes or times changed</summary>
        Values = 2,
        /// <summary>Layers or properties were added, removed, renamed or reordered</summary>
        Structure = 4,
        Selection = 8,
        All = Frame | Values | Structure | Selection,
    }

    /// <summary>
    /// The opened project with its file and undo steps. Edits are shown immediately, but only become
    /// a step for undo with <see cref="Commit"/>, so that dragging something is a single step.
    /// </summary>
    public class DocumentViewModel
    {
        private const int MaximumUndoSteps = 200;

        private readonly List<string> undoSteps = [];
        private readonly Stack<string> redoSteps = [];
        private string committed;
        private string saved;

        public Project Project { get; private set; } = new();
        public string? FilePath { get; private set; }

        public bool CanUndo => undoSteps.Count > 0;
        public bool CanRedo => redoSteps.Count > 0;
        public bool HasUnsavedChanges => committed != saved;

        public event Action<Change>? Changed;

        /// <summary>Another project was opened</summary>
        public event Action? Opened;

        /// <summary>
        /// Undo or redo loaded the project again. The parameter is the project from before, whose
        /// layers and keyframes do not exist anymore.
        /// </summary>
        public event Action<Project>? Restored;

        public DocumentViewModel()
        {
            committed = saved = Project.Save();
        }

        public void Notify(Change change) => Changed?.Invoke(change);

        public void New() => Open(new Project(), null);

        public void Open(Project project, string? path)
        {
            Project = project;
            FilePath = path;
            committed = saved = project.Save();
            undoSteps.Clear();
            redoSteps.Clear();
            Opened?.Invoke();
            Notify(Change.All);
        }

        public void MarkAsSaved(string path)
        {
            FilePath = path;
            saved = committed;
            Notify(Change.Structure);
        }

        public void SetFormat(int width, int height, int fps, int length)
        {
            var oldLength = Project.Length;
            Project.Width = Math.Clamp(width, 1, Project.MaximumSize);
            Project.Height = Math.Clamp(height, 1, Project.MaximumSize);
            Project.Fps = Math.Clamp(fps, 1, 1000);
            Project.Length = Math.Clamp(length, 1, Project.MaximumLength);

            // Layers that were visible until the end stay so
            foreach (var layer in Project.Layers.Where(x => x.End == oldLength && x.Start < Project.Length)) layer.End = Project.Length;

            Commit();
            Notify(Change.All);
        }

        #region Undo

        /// <summary>Completes an edit, nothing happens when there was no change.</summary>
        public void Commit()
        {
            var current = Project.Save();
            if (current == committed) return;

            undoSteps.Add(committed);
            if (undoSteps.Count > MaximumUndoSteps) undoSteps.RemoveAt(0);
            redoSteps.Clear();
            committed = current;
        }

        public void Undo()
        {
            Commit();
            if (!CanUndo) return;

            redoSteps.Push(committed);
            committed = undoSteps[^1];
            undoSteps.RemoveAt(undoSteps.Count - 1);
            Restore();
        }

        public void Redo()
        {
            Commit();
            if (!CanRedo) return;

            undoSteps.Add(committed);
            committed = redoSteps.Pop();
            Restore();
        }

        private void Restore()
        {
            var old = Project;
            Project = Project.Load(committed);
            Restored?.Invoke(old);
            Notify(Change.All);
        }

        #endregion
    }
}
