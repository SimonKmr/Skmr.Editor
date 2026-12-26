using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Data.Notes;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Text;

namespace Skmr.Editor.Material.Files
{
    /// <param name="Path">Complete path of the file, empty for something that is saved in the collection itself</param>
    /// <param name="Folder">Inside of the opened folder, empty for the folder itself</param>
    public record SourceFile(string Path, string Folder, FileKind Kind)
    {
        public string Name { get; init; } = System.IO.Path.GetFileName(Path);

        /// <summary>false for something that is saved in the collection itself</summary>
        public bool IsFile => Path != "";

        /// <summary>When its content was changed the last time, normally the end of the recording. Only known for the files of a <see cref="SourceFolder"/></summary>
        public DateTimeOffset Date { get; init; }
    }

    /// <summary>
    /// A folder with scripts and the files that belong to them, for example a vault of Obsidian. The files are never changed. Only the notes of the user, the analysis and its profile are saved next to them.
    /// </summary>
    public class SourceFolder
    {
        private readonly Dictionary<string, List<SourceFile>> files;

        public string Path { get; }

        /// <summary>Only the ones that can be used</summary>
        public IReadOnlyList<SourceFile> Files { get; }

        /// <summary>The paths of all files about which the user wrote something down</summary>
        public IReadOnlyList<string> Notes { get; }

        /// <summary>The paths of all videos that were analyzed</summary>
        public IReadOnlyList<string> Analyses { get; }

        /// <summary>Reads the names of all files, which takes a moment in large folders.</summary>
        public SourceFolder(string path)
        {
            Path = System.IO.Path.GetFullPath(path);
            var all = FindFiles(Path).ToArray();
            Files = all.Where(x => x.Kind != FileKind.Other).ToArray();
            Notes = all.Select(x => FileNotes.GetFile(x.Path)).OfType<string>().ToArray();
            Analyses = all.Select(x => VideoAnalysis.GetVideo(x.Path)).OfType<string>().ToArray();
            files = Files.GroupBy(x => GetKey(System.IO.Path.GetFileName(x.Path))).ToDictionary(x => x.Key, x => x.ToList());
        }

        private static IEnumerable<SourceFile> FindFiles(string root)
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 32, AttributesToSkip = 0 };
            return new FileSystemEnumerable<SourceFile>(root, (ref FileSystemEntry entry) => new SourceFile(
                entry.ToFullPath(),
                System.IO.Path.GetRelativePath(root, entry.Directory.ToString()) is var folder and not "." ? folder.Replace('\\', '/') : "",
                FileKinds.Get(entry.FileName.ToString()))
                {
                    Date = entry.LastWriteTimeUtc,
                }, options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && !entry.FileName.StartsWith("."),
                // Settings and deleted files
                ShouldRecursePredicate = (ref FileSystemEntry entry) => !entry.FileName.StartsWith(".")
                    && !entry.FileName.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) && !entry.FileName.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase),
            };
        }

        public bool Contains(string path) => Files.Any(x => x.Path == path);

        /// <summary>
        /// Finds the file of a link. The name is enough, like in Obsidian it does not matter in which folder the file is.
        /// </summary>
        /// <param name="folder">The one of the script, it is preferred if there are several files with the same name</param>
        public SourceFile? Find(string link, string folder = "")
        {
            var parts = link.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(x => x is not ("." or "..")).ToArray();
            if (parts.Length == 0 || !files.TryGetValue(GetKey(parts[^1]), out var found)) return null;

            var linkFolder = GetKey(string.Join('/', parts[..^1]));
            return found
                .Where(x => linkFolder == "" || ("/" + GetKey(x.Folder)).EndsWith("/" + linkFolder))
                .OrderByDescending(x => GetKey(x.Folder) == linkFolder && linkFolder != "")
                .ThenByDescending(x => x.Folder == folder)
                .ThenBy(x => x.Folder.Length)
                .FirstOrDefault();
        }

        // macOS stores umlauts in another way than they are typed
        private static string GetKey(string name) => name.Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }
}
