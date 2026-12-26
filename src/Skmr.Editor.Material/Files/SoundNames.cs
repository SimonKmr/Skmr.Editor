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

        // Changes that a folder can not remember, until the program is closed
        private readonly ConcurrentDictionary<string, SortedDictionary<int, string>> unsaved = new(FilesViewModel.PathComparer);
        private readonly object saving = new();

        /// <summary>Where a folder remembers the names</summary>
        public static string GetPath(string folder) => Path.Combine(folder, "sound.names.json");

        /// <summary>Reads files.</summary>
        /// <param name="file">A video</param>
        /// <returns>For the index of a sound, only the ones that were renamed</returns>
        public IReadOnlyDictionary<int, string> Get(string file)
        {
            var result = new Dictionary<int, string>();
            // The closest folder is the most important one
            for (var folder = Path.GetDirectoryName(file); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            {
                if (unsaved.TryGetValue(folder, out var changes)) Add(changes);
                try
                {
                    Add(Load(folder));
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    // The other names can still be used
                }
            }
            foreach (var original in result.Where(x => x.Value == "").Select(x => x.Key).ToArray()) result.Remove(original);
            return result.Count == 0 ? Empty : result;

            void Add(SortedDictionary<int, string> names)
            {
                foreach (var (number, name) in names) result.TryAdd(number - 1, name.Trim());
            }
        }

        /// <summary>For all videos in the folder of the file.</summary>
        /// <param name="name">Empty for the original one</param>
        /// <returns>Why the folder can not remember it, null without problems. The name is used anyway until the program is closed</returns>
        public string? Set(string file, int track, string name)
        {
            var folder = Path.GetDirectoryName(file)!;
            lock (saving)
            {
                // A new one, because the old one can be read at the same time
                var changes = unsaved.TryGetValue(folder, out var known) ? new SortedDictionary<int, string>(known) : [];
                changes[track + 1] = name;
                try
                {
                    var names = Load(folder);
                    // Without a name in one of the folders above, nothing has to be remembered for the original one
                    var inherited = Get(folder);
                    foreach (var (number, changed) in changes)
                    {
                        if (changed == "" && !inherited.ContainsKey(number - 1)) names.Remove(number);
                        else names[number] = changed;
                    }
                    Save(folder, names);
                    unsaved.TryRemove(folder, out _);
                    return null;
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    unsaved[folder] = changes;
                    return "The folder can not remember the name: " + e.Message;
                }
            }
        }

        // Counted from 1, because the file can also be written by hand. An empty name is the original one, although a folder above has another one
        private static SortedDictionary<int, string> Load(string folder)
        {
            var path = GetPath(folder);
            if (!File.Exists(path)) return [];
            try
            {
                if (JsonSerializer.Deserialize<Content>(File.ReadAllText(path), options)?.Names is { } names && names.Values.All(x => x is not null)) return names;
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
