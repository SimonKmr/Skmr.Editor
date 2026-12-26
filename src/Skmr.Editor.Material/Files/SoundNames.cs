using Skmr.Editor.Material.ViewModels;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Skmr.Editor.Material.Files
{
    /// <summary>
    /// What the sounds of the videos in a folder are called, for example the second one "Microphone". A recording program always writes them in the same order.
    /// The folder remembers it in a file, which also applies to the folders in it. Can be used by every thread.
    /// </summary>
    public class SoundNames
    {
        private record Content(SortedDictionary<int, string> Names);

        private static readonly JsonSerializerOptions options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true };

        /// <summary>Nothing was renamed</summary>
        public static IReadOnlyDictionary<int, string> Empty { get; } = new Dictionary<int, string>();

        // Of folders in which nothing can be written, until the program is closed
        private readonly ConcurrentDictionary<string, SortedDictionary<int, string>> unsaved = new(FilesViewModel.PathComparer);

        /// <summary>Where a folder remembers the names</summary>
        public static string GetPath(string folder) => Path.Combine(folder, "sound.names.json");

        /// <summary>Reads files.</summary>
        /// <param name="file">A video</param>
        /// <returns>For the index of a sound, only the ones that were renamed</returns>
        public IReadOnlyDictionary<int, string> Get(string file)
        {
            var result = new Dictionary<int, string>();
            for (var folder = Path.GetDirectoryName(file); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            {
                try
                {
                    // The closest folder is the most important one
                    foreach (var (number, name) in unsaved.TryGetValue(folder, out var known) ? known : Load(folder)) result.TryAdd(number - 1, name);
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    // The other names can still be used
                }
            }
            return result.Count == 0 ? Empty : result;
        }

        /// <summary>For all videos in the folder of the file.</summary>
        /// <param name="name">Empty for the original one</param>
        /// <returns>Why the folder can not remember it, null without problems. The name is used anyway until the program is closed</returns>
        public string? Set(string file, int track, string name)
        {
            var folder = Path.GetDirectoryName(file)!;
            SortedDictionary<int, string>? names = null;
            try
            {
                names = unsaved.TryGetValue(folder, out var known) ? new(known) : Load(folder);
                Change(names);
                Save(folder, names);
                unsaved.TryRemove(folder, out _);
                return null;
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                if (names is null) Change(names = []);
                unsaved[folder] = names;
                return "The folder can not remember the name: " + e.Message;
            }

            void Change(SortedDictionary<int, string> values)
            {
                if (name == "") values.Remove(track + 1);
                else values[track + 1] = name;
            }
        }

        // Counted from 1, because the file can also be written by hand
        private static SortedDictionary<int, string> Load(string folder)
        {
            var path = GetPath(folder);
            if (!File.Exists(path)) return [];
            try
            {
                if (JsonSerializer.Deserialize<Content>(File.ReadAllText(path), options)?.Names is { } names && names.Values.All(x => !string.IsNullOrWhiteSpace(x))) return names;
            }
            catch (JsonException) { }
            throw new InvalidDataException($"{path} is damaged");
        }

        // An existing file is only replaced when the new one is complete. Without names there is no file
        private static void Save(string folder, SortedDictionary<int, string> names)
        {
            var path = GetPath(folder);
            if (names.Count == 0)
            {
                File.Delete(path);
                return;
            }
            var temporary = path + ".part";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Content(names), options));
            File.Move(temporary, path, true);
        }
    }
}
