using Skmr.Editor.MotionGraphics.UI.Models;
using System;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>The workspace of the project. It is saved with the project and can be changed at any time.</summary>
    public class WorkspacesViewModel
    {
        private readonly DocumentViewModel document;

        public Workspace Current { get; private set; }

        /// <summary>Also after undo or when another project was opened</summary>
        public event Action? CurrentChanged;

        public WorkspacesViewModel(DocumentViewModel document)
        {
            this.document = document;
            Current = document.Project.Workspace;
            document.Changed += change =>
            {
                if (!change.HasFlag(Change.Structure) || Current == document.Project.Workspace) return;
                Current = document.Project.Workspace;
                CurrentChanged?.Invoke();
            };
        }

        public void Select(Workspace workspace)
        {
            if (workspace == Current) return;
            document.Project.Workspace = workspace;
            document.Commit();
            document.Notify(Change.Structure);
        }
    }
}
