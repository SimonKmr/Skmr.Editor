using System;

namespace Skmr.Editor.Material.Files
{
    /// <summary>
    /// The undo steps of the program. The files have their own ones, which have to be in the right order with them.
    /// </summary>
    public interface IEditHistory
    {
        /// <summary>
        /// How many edits lead to the current state. A new edit increases it by one, undo and redo change it back. Always the same number if there are no other steps
        /// </summary>
        int Version { get; }

        /// <summary>There is a new step for undo</summary>
        event Action? Committed;

        /// <summary>Completes an edit, nothing happens when there was no change.</summary>
        void Commit();

        /// <summary>Applies the input that is still typed.</summary>
        void CompleteInput();
    }
}
