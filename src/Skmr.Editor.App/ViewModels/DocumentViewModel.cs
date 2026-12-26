using Skmr.Editor.App.Models;
using Skmr.Editor.Material.Files;
using Skmr.Editor.MotionGraphics.Elements;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skmr.Editor.App.ViewModels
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
    public class DocumentViewModel : IEditHistory
    {
        private const int MaximumUndoSteps = 200;

        /// <summary>The project at one point of the history. It stays the same object if only the layout changes.</summary>
        private class Step(string text, int version)
        {
            public int Version { get; } = version;
            public string Text { get; set; } = text;
        }

        private readonly List<Step> undoSteps = [];
        private readonly Stack<Step> redoSteps = [];
        private Step committed;
        private string saved;

        public Project Project { get; private set; } = new();
        public string? FilePath { get; private set; }

        public bool CanUndo => undoSteps.Count > 0;
        public bool CanRedo => redoSteps.Count > 0;
        public bool HasUnsavedChanges => committed.Text != saved;

        /// <summary>How many edits lead to the current state</summary>
        public int Version => committed.Version;

        public event Action<Change>? Changed;

        /// <summary>There is a new step for undo</summary>
        public event Action? Committed;

        /// <summary>Another project was opened</summary>
        public event Action? Opened;

        /// <summary>The input that is still typed has to be applied now, before something else is edited</summary>
        public event Action? InputCompleting;

        /// <summary>Another composition is edited, also after another project was opened</summary>
        public event Action? CompositionOpened;

        /// <summary>
        /// The edited composition was adapted to another format. It has as many layers as before, the
        /// parameters are the old layers and the old length.
        /// </summary>
        public event Action<IReadOnlyList<Layer>, int>? LayersReplaced;

        /// <summary>
        /// Undo or redo loaded the project again. The parameter is the project from before, whose
        /// layers and keyframes do not exist anymore.
        /// </summary>
        public event Action<Project>? Restored;

        public DocumentViewModel()
        {
            committed = new Step(saved = Project.Save(), 0);
        }

        public void Notify(Change change) => Changed?.Invoke(change);

        public void New() => Open(new Project(), null);

        public void Open(Project project, string? path)
        {
            Project = project;
            FilePath = path;
            if (path is not null) FindMovedFiles(project, path);
            committed = new Step(saved = project.Save(), 0);
            undoSteps.Clear();
            redoSteps.Clear();
            Opened?.Invoke();
            CompositionOpened?.Invoke();
            Notify(Change.All);
        }

        // The takes are in a folder next to the project, which can have been moved or copied together with it. The same is possible for the layout.
        private static void FindMovedFiles(Project project, string path)
        {
            if (project.Layout is not null && !File.Exists(project.Layout))
            {
                var layout = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileName(project.Layout));
                if (File.Exists(layout)) project.Layout = layout;
            }
            foreach (var take in project.Recordings.SelectMany(x => x.Takes))
            {
                take.Path = Find(take.Path);
                if (take.Video is not null) take.Video = Find(take.Video);
            }

            string Find(string file)
            {
                var folder = Path.GetFileName(Path.GetDirectoryName(file));
                if (string.IsNullOrEmpty(folder)) return file;
                var moved = Path.Combine(Path.GetDirectoryName(path)!, folder, Path.GetFileName(file));
                return File.Exists(moved) ? moved : file;
            }
        }

        /// <summary>Edits the video or a template.</summary>
        /// <param name="content">What the placeholders of a template show</param>
        public void OpenComposition(Composition composition, TemplateContent? content = null)
        {
            if (composition == Project.Current && content == Project.Content) return;
            CompleteInput();
            Project.Open(composition, content);
            NotifyOpened();
        }

        /// <summary>Applies the input that is still typed to the composition it was typed for.</summary>
        public void CompleteInput()
        {
            InputCompleting?.Invoke();
            Commit();
        }

        /// <summary>Another composition is opened in the project.</summary>
        public void NotifyOpened()
        {
            CompositionOpened?.Invoke();
            Notify(Change.All);
        }

        /// <param name="text">What was written to the file, null if nothing was changed since then</param>
        public void MarkAsSaved(string path, string? text = null)
        {
            FilePath = path;
            saved = text ?? committed.Text;
            Notify(Change.Structure);
        }

        public void SetFormat(int width, int height, int fps, int length)
        {
            var oldLength = Project.Length;
            var isLengthChanged = length != oldLength;

            // The default templates that were not changed, they can have another name
            var defaults = DefaultTemplates.Create(Project).Select(SaveContent).ToList();
            var unchanged = Project.Templates.Select(x => (Template: x, Index: defaults.IndexOf(SaveContent(x)))).Where(x => x.Index >= 0).ToArray();

            var (oldWidth, oldHeight, oldFps) = (Project.Width, Project.Height, Project.Fps);
            Project.Width = Math.Clamp(width, 1, Project.MaximumSize);
            Project.Height = Math.Clamp(height, 1, Project.MaximumSize);
            Project.Fps = Math.Clamp(fps, 1, 1000);

            // Everything stays at its time
            Layer[]? oldLayers = null;
            if (Project.Fps != oldFps)
            {
                foreach (var composition in Project.Compositions) composition.Retime(Project.Fps / (double)oldFps);
                oldLayers = [.. Project.Layers];
            }
            if (isLengthChanged)
            {
                // Layers that were visible until the end stay so
                var end = Project.Length;
                Project.Length = Math.Clamp(length, 1, Project.MaximumLength);
                foreach (var layer in Project.Layers.Where(x => x.End == end && x.Start < Project.Length)) layer.End = Project.Length;
                foreach (var (parent, layer, _) in Project.Graphics.Where(x => x.Graphic.Composition == Project.Current.Name).ToArray()) Project.FitGraphic(parent, layer, end);
            }
            FitClips(oldWidth, oldHeight);
            Project.UpdateClips();

            // They fit to the new format, unless it is the length of the edited one that was changed
            foreach (var (template, index) in unchanged)
            {
                if (template == Project.Current && isLengthChanged) continue;
                var fitting = DefaultTemplates.Create(Project)[index];
                for (int i = 0; i < fitting.Layers.Count; i++) fitting.Layers[i].IsExpanded = template.Layers[i].IsExpanded;
                if (template == Project.Current) oldLayers = [.. template.Layers];
                template.Length = fitting.Length;
                template.Layers.Clear();
                template.Layers.AddRange(fitting.Layers);
            }

            Commit();
            if (oldLayers is not null) LayersReplaced?.Invoke(oldLayers, oldLength);
            Notify(Change.All);
        }

        // Clips that filled the picture or were in its center stay so
        private void FitClips(int oldWidth, int oldHeight)
        {
            foreach (var clip in Project.Main.Layers.Where(x => x.Element is Video or Image))
            {
                foreach (var property in clip.AnimatedProperties.Where(x => x.Kind == ValueKind.Vector && !x.IsAnimated))
                {
                    if (property.Value.SequenceEqual([oldWidth, oldHeight])) property.SetValue(0, [Project.Width, Project.Height]);
                    else if (property.Value.SequenceEqual([oldWidth / 2.0, oldHeight / 2.0])) property.SetValue(0, [Project.Width / 2.0, Project.Height / 2.0]);
                }
            }
        }

        /// <returns>Everything except of the name</returns>
        public static string SaveContent(Composition composition)
        {
            var json = Project.SaveComposition(composition);
            json.Remove("name");
            return json.ToString();
        }

        #region Undo

        /// <summary>Completes an edit, nothing happens when there was no change.</summary>
        public void Commit()
        {
            var current = Project.Save();
            if (current == committed.Text) return;

            undoSteps.Add(committed);
            if (undoSteps.Count > MaximumUndoSteps) undoSteps.RemoveAt(0);
            redoSteps.Clear();
            committed = new Step(current, committed.Version + 1);
            Committed?.Invoke();
        }

        /// <summary>Changes the project, but is no step for undo, because it is not part of the video.</summary>
        public void SetLayout(string? path)
        {
            if (Project.Layout == path) return;
            Commit();
            Project.Layout = path;
            committed.Text = Project.Save();
            Notify(Change.Structure);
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
            Project = Project.Load(committed.Text);
            if (Project.Layout != old.Layout)
            {
                Project.Layout = old.Layout;
                committed.Text = Project.Save();
            }

            // The template stays open, unless it does not exist anymore
            var template = old.Current == old.Main ? null : Project.FindTemplate(old.Current.Name);
            // Only its name was changed back
            if (template is null && old.Current != old.Main && old.Templates.Count == Project.Templates.Count) template = Project.Templates[old.Templates.IndexOf(old.Current)];
            var isRemoved = template is null && old.Current != old.Main;
            if (isRemoved) Project.Open(Project.Templates[Math.Min(old.Templates.IndexOf(old.Current), Project.Templates.Count - 1)], null);
            else if (template is not null) Project.Open(template, old.Content);
            Restored?.Invoke(old);
            if (isRemoved) CompositionOpened?.Invoke();
            Notify(Change.All);
        }

        #endregion
    }
}
