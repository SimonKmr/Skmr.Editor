using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Text;

namespace Skmr.Editor.MotionGraphics.UI.Obsidian
{
    /// <param name="Path">Complete path of the file</param>
    /// <param name="Folder">Inside of the vault, empty for the vault itself</param>
    public record ObsidianFile(string Path, string Folder, DateTime Modified)
    {
        public string Name { get; } = System.IO.Path.GetFileNameWithoutExtension(Path);
    }

    /// <summary>A folder with notes and the files that belong to them. Nothing in it is changed.</summary>
    public class ObsidianVault
    {
        private readonly Dictionary<string, List<ObsidianFile>> files;

        public string Path { get; }

        /// <summary>The last one that was changed comes first</summary>
        public IReadOnlyList<ObsidianFile> Notes { get; }

        /// <summary>Reads the names of all files, which takes a moment in large vaults.</summary>
        public ObsidianVault(string path)
        {
            Path = System.IO.Path.GetFullPath(path);
            var all = FindFiles(Path).ToArray();
            files = all.GroupBy(x => GetKey(System.IO.Path.GetFileName(x.Path))).ToDictionary(x => x.Key, x => x.ToList());
            Notes = all.Where(x => x.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Modified).ToArray();
        }

        /// <summary>The vaults that are known to Obsidian on this computer, the last one that was open comes first</summary>
        public static IReadOnlyList<string> FindKnown()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] folders =
            [
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obsidian"),
                // Packages for Linux have their own folders
                System.IO.Path.Combine(home, ".var", "app", "md.obsidian.Obsidian", "config", "obsidian"),
                System.IO.Path.Combine(home, "snap", "obsidian", "current", ".config", "obsidian"),
            ];
            return folders.SelectMany(x => ReadKnown(System.IO.Path.Combine(x, "obsidian.json"))).Distinct().ToArray();
        }

        private static string[] ReadKnown(string file)
        {
            try
            {
                if (!File.Exists(file) || JObject.Parse(File.ReadAllText(file))["vaults"] is not JObject vaults) return [];
                return vaults.Properties()
                    .Select(x => x.Value)
                    .OfType<JObject>()
                    .OrderByDescending(x => (bool?)x["open"] ?? false)
                    .ThenByDescending(x => (long?)x["ts"] ?? 0)
                    .Select(x => (string?)x["path"])
                    .OfType<string>()
                    .Where(Directory.Exists)
                    .ToArray();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or FormatException or InvalidCastException)
            {
                // The folder can still be selected
                return [];
            }
        }

        private static IEnumerable<ObsidianFile> FindFiles(string root)
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 32, AttributesToSkip = 0 };
            return new FileSystemEnumerable<ObsidianFile>(root, (ref FileSystemEntry entry) => new ObsidianFile(
                entry.ToFullPath(),
                System.IO.Path.GetRelativePath(root, entry.Directory.ToString()) is var folder and not "." ? folder.Replace('\\', '/') : "",
                entry.LastWriteTimeUtc.LocalDateTime), options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && !entry.FileName.StartsWith("."),
                // Settings and deleted notes
                ShouldRecursePredicate = (ref FileSystemEntry entry) => !entry.FileName.StartsWith("."),
            };
        }

        /// <summary>
        /// Finds the file of a link. Like in Obsidian the name is enough, it does not matter in which folder the file is.
        /// </summary>
        public ObsidianFile? Find(string link, ObsidianFile note)
        {
            var parts = link.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(x => x is not ("." or "..")).ToArray();
            if (parts.Length == 0 || !files.TryGetValue(GetKey(parts[^1]), out var found)) return null;

            var folder = GetKey(string.Join('/', parts[..^1]));
            return found
                .Where(x => folder == "" || ("/" + GetKey(x.Folder)).EndsWith("/" + folder))
                .OrderByDescending(x => GetKey(x.Folder) == folder && folder != "")
                .ThenByDescending(x => x.Folder == note.Folder)
                .ThenBy(x => x.Folder.Length)
                .FirstOrDefault();
        }

        // macOS stores umlauts in another way than they are typed
        private static string GetKey(string name) => name.Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }
}
