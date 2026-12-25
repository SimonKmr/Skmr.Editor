using System;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>The text of the video. While it is written, the editor has its own undo steps, the whole edit is a single one for the project.</summary>
    public class ScriptViewModel
    {
        private readonly DocumentViewModel document;

        public string Text { get; private set; } = "";

        /// <summary>By undo or because another project was opened, not by <see cref="Edit"/></summary>
        public event Action? Replaced;

        public ScriptViewModel(DocumentViewModel document)
        {
            this.document = document;
            document.Changed += change =>
            {
                if (!change.HasFlag(Change.Structure) || Text == document.Project.Script) return;
                Text = document.Project.Script;
                Replaced?.Invoke();
            };
        }

        public void Edit(string text)
        {
            if (text != document.Project.Script) document.Project.IsScriptEdited = true;
            document.Project.Script = Text = text;
        }

        /// <summary>Completes the edit.</summary>
        public void Commit()
        {
            document.Commit();
            document.Notify(Change.Values);
        }
    }
}
