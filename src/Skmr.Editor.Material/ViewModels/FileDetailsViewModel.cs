using Skmr.Editor.Material.Files;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.ViewModels
{
    /// <summary>The metadata of the opened file. They are only read while they are visible.</summary>
    public class FileDetailsViewModel
    {
        private readonly IFileCollection collection;
        private readonly IEditHistory history;
        private readonly FilesViewModel files;
        private int loads;

        /// <summary>It stays the same for all files</summary>
        public bool IsVisible { get; private set; }

        /// <summary>null as long as they are loading</summary>
        public IReadOnlyList<DetailSection>? Sections { get; private set; }

        public event Action? VisibilityChanged;
        public event Action? SectionsChanged;

        public FileDetailsViewModel(IFileCollection collection, IEditHistory history, FilesViewModel files)
        {
            (this.collection, this.history, this.files) = (collection, history, files);
            files.OpenedChanged += () => Load(isOther: true);
            // Another program can have changed it
            files.OpenedAgain += () => Load(isOther: false);
            collection.ContentChanged += () =>
            {
                if (files.Opened is { IsFile: false }) Load(isOther: false);
            };
        }

        public void Toggle()
        {
            // Hiding a text box does not complete its input
            if (IsVisible) history.CompleteInput();
            IsVisible = !IsVisible;
            if (IsVisible) Load(isOther: true);
            VisibilityChanged?.Invoke();
        }

        private async void Load(bool isOther)
        {
            if (!IsVisible) return;
            var load = ++loads;
            if (files.Opened is { IsFile: false })
            {
                SetSections(collection.GetContentDetails());
                return;
            }

            if (isOther) SetSections(files.Opened is null ? [] : null);
            if (files.Opened is not { } file) return;
            var sections = await Task.Run(() => FileDetails.Read(file.Path, file.Kind));
            // Another one was opened in the meantime
            if (load == loads) SetSections(sections);
        }

        private void SetSections(IReadOnlyList<DetailSection>? sections)
        {
            Sections = sections;
            SectionsChanged?.Invoke();
        }
    }
}
