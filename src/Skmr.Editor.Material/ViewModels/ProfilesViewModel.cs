using Skmr.Editor.Analyzer;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.ViewModels
{
    /// <summary>What the next analysis of a video measures. This depends on its folder.</summary>
    public class ProfilesViewModel
    {
        // Of folders in which nothing can be written, until the program is closed
        private readonly ConcurrentDictionary<string, AnalysisProfile> unsaved = new(FilesViewModel.PathComparer);
        // They can be chosen again after another one replaced them, until the program is closed
        private readonly List<AnalysisProfile> custom = [];
        private int loads;

        /// <summary>For <see cref="Folder"/>, null as long as it is loading, if it is damaged, or if there is no folder</summary>
        public AnalysisProfile? Opened { get; private set; }

        /// <summary>Its profile can be chosen, null for none</summary>
        public string? Folder { get; private set; }

        /// <summary>The folder that remembers <see cref="Opened"/>, it can be one above <see cref="Folder"/>. null if none of them has a profile</summary>
        public string? Source { get; private set; }

        /// <summary>What can be chosen: the presets, and the ones of all folders that were opened</summary>
        public IReadOnlyList<AnalysisProfile> Choices { get; private set; } = AnalysisProfile.Presets;

        /// <summary>Why it can not be read or saved, null without problems</summary>
        public string? Error { get; private set; }

        public event Action? OpenedChanged;

        /// <summary>For a program that calls <see cref="Open"/> itself</summary>
        public ProfilesViewModel() { }

        /// <summary>Always shows the one for the folder of the opened file.</summary>
        public ProfilesViewModel(FilesViewModel files)
        {
            void Update() => Open(files.Opened is { IsFile: true } file ? Path.GetDirectoryName(file.Path) : null);
            files.OpenedChanged += Update;
            // Another program can have changed it
            files.OpenedAgain += Update;
        }

        /// <summary>Reads files, can be used by every thread.</summary>
        /// <exception cref="InvalidDataException">The file with it is damaged</exception>
        /// <exception cref="IOException"/>
        /// <exception cref="UnauthorizedAccessException"/>
        public AnalysisProfile Get(string file) => Find(Path.GetDirectoryName(file)).Profile;

        /// <inheritdoc cref="Get"/>
        public AnalysisProfile GetForFolder(string folder) => Find(folder).Profile;

        private (AnalysisProfile Profile, string? Source) Find(string? folder)
        {
            for (; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            {
                if ((unsaved.TryGetValue(folder, out var profile) ? profile : AnalysisProfile.Load(folder)) is { } found) return (found, folder);
            }
            return (AnalysisProfile.Standard, null);
        }

        /// <summary>Reads the profile of a folder again if it is already the current one.</summary>
        public async void Open(string? folder)
        {
            var load = ++loads;
            if (folder != Folder)
            {
                Folder = folder;
                Set(null, null, null);
            }
            if (folder is null) return;

            var (profile, source, error) = await Task.Run<(AnalysisProfile?, string?, string?)>(() =>
            {
                try
                {
                    var (found, where) = Find(folder);
                    return (found, where, null);
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    return (null, null, e.Message);
                }
            });
            // Something else was opened or chosen in the meantime
            if (load == loads) Set(profile, source, error);
        }

        /// <summary><see cref="Folder"/> remembers it. Folders in it that have their own one keep it.</summary>
        public void Choose(AnalysisProfile profile)
        {
            if (Folder is not string folder || profile == Opened) return;
            loads++;
            unsaved.TryRemove(folder, out _);
            string? error = null;
            try
            {
                profile.Save(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                unsaved[folder] = profile;
                error = "The folder can not remember the profile: " + e.Message;
            }
            Set(profile, folder, error);
        }

        private void Set(AnalysisProfile? profile, string? source, string? error)
        {
            (Opened, Source, Error) = (profile, source, error);
            if (profile is not null && !AnalysisProfile.Presets.Contains(profile) && !custom.Contains(profile))
            {
                // It was edited
                custom.RemoveAll(x => x.Name == profile.Name);
                custom.Add(profile);
            }
            Choices = [.. AnalysisProfile.Presets, .. custom];
            OpenedChanged?.Invoke();
        }
    }
}
