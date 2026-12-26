using System;
using System.Collections.Generic;

namespace Skmr.Editor.Material.Files
{
    /// <summary>
    /// The files that belong together, for example the ones of a project. It decides where the list is saved.
    /// </summary>
    public interface IFileCollection
    {
        /// <summary>For the user, for example "Project"</summary>
        string Name { get; }

        /// <summary>The folder that is opened together with it, null for none</summary>
        string? Folder { get; }

        /// <summary>Another one was opened</summary>
        event Action? Opened;

        /// <summary>Other files belong to it</summary>
        event Action? Changed;

        /// <summary>Something about the <see cref="SourceFile"/> without a path changed</summary>
        event Action? ContentChanged;

        /// <param name="opened">The one that is shown at the moment, null for none</param>
        IReadOnlyList<SourceFile> GetFiles(SourceFile? opened);

        /// <param name="paths">None of them belongs to it yet, can be empty</param>
        void Add(IReadOnlyList<string> paths);

        /// <summary>The file is not deleted.</summary>
        void Remove(string path);

        /// <returns>The details of the <see cref="SourceFile"/> without a path</returns>
        IReadOnlyList<DetailSection> GetContentDetails();
    }
}
