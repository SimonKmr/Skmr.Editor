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
        private readonly FilesViewModel files;
        private int loads;

        /// <summary>It stays the same for all files</summary>
        public bool IsVisible { get; private set; }

        /// <summary>null as long as they are loading</summary>
        public IReadOnlyList<DetailSection>? Sections { get; private set; }

        public event Action? VisibilityChanged;
        public event Action? SectionsChanged;

        public FileDetailsViewModel(IFileCollection collection, FilesViewModel files)
        {
            (this.collection, this.files) = (collection, files);
            files.OpenedChanged += () => Load(isOther: true);
            files.OpenedAgain += Reload;
            collection.ContentChanged += () =>
            {
                if (files.Opened is { IsFile: false }) Load(isOther: false);
            };
        }

        public void Toggle() => SetVisible(!IsVisible);

        public void SetVisible(bool isVisible)
        {
            if (IsVisible == isVisible) return;
            IsVisible = isVisible;
            if (IsVisible) Load(isOther: true);
            VisibilityChanged?.Invoke();
        }

        /// <summary>Another program can have changed the file.</summary>
        public void Reload() => Load(isOther: false);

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
