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
        private readonly FilesViewModel files;

        // Of folders in which nothing can be written, until the program is closed
        private readonly ConcurrentDictionary<string, AnalysisProfile> unsaved = new(FilesViewModel.PathComparer);
        // They can be chosen again after another one replaced them, until the program is closed
        private readonly List<AnalysisProfile> custom = [];
        private string? folder;
        private int loads;

        /// <summary>For the opened file, null as long as it is loading, if it is damaged, or if no file is opened</summary>
        public AnalysisProfile? Opened { get; private set; }

        /// <summary>The folder that remembers <see cref="Opened"/>, it can be one above the file. null if none of them has a profile</summary>
        public string? Source { get; private set; }

        /// <summary>What can be chosen: the presets, and the ones of all folders that were opened</summary>
        public IReadOnlyList<AnalysisProfile> Choices { get; private set; } = AnalysisProfile.Presets;

        /// <summary>Why it can not be read or saved, null without problems</summary>
        public string? Error { get; private set; }

        public event Action? OpenedChanged;

        public ProfilesViewModel(FilesViewModel files)
        {
            this.files = files;
            files.OpenedChanged += Open;
            // Another program can have changed it
            files.OpenedAgain += Open;
        }

        /// <summary>Reads files, can be used by every thread.</summary>
        /// <exception cref="InvalidDataException">The file with it is damaged</exception>
        /// <exception cref="IOException"/>
        /// <exception cref="UnauthorizedAccessException"/>
        public AnalysisProfile Get(string file) => Find(Path.GetDirectoryName(file)).Profile;

        private (AnalysisProfile Profile, string? Source) Find(string? folder)
        {
            for (; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            {
                if ((unsaved.TryGetValue(folder, out var profile) ? profile : AnalysisProfile.Load(folder)) is { } found) return (found, folder);
            }
            return (AnalysisProfile.Standard, null);
        }

        private async void Open()
        {
            var load = ++loads;
            var next = files.Opened is { IsFile: true } file ? Path.GetDirectoryName(file.Path) : null;
            if (next != folder)
            {
                folder = next;
                Set(null, null, null);
            }
            if (folder is null) return;

            var (profile, source, error) = await Task.Run<(AnalysisProfile?, string?, string?)>(() =>
            {
                try
                {
                    var (found, where) = Find(next);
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

        /// <summary>The folder of the opened file remembers it. Folders in it that have their own one keep it.</summary>
        public void Choose(AnalysisProfile profile)
        {
            if (folder is null || profile == Opened) return;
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
