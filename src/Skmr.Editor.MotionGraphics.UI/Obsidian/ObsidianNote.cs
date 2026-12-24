using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Skmr.Editor.MotionGraphics.UI.Obsidian
{
    /// <summary>The text of a note together with the pictures that are shown in it</summary>
    /// <param name="Images">Paths in the order of the text</param>
    /// <param name="Skipped">Pictures that do not exist, are online or have a format that can not be read</param>
    public partial record ObsidianNote(string Text, IReadOnlyList<string> Images, IReadOnlyList<string> Skipped)
    {
        private static readonly string[] imageExtensions = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"];
        private static readonly string[] otherImageExtensions = [".svg", ".avif", ".heic", ".heif", ".tif", ".tiff"];

        // ![[Picture.png|300]] or ![Text](Folder/Picture.png "Title")
        [GeneratedRegex(@"!\[\[(?<wiki>[^\]\n]+)\]\]|!\[[^\]\n]*\]\(\s*(?:<(?<link>[^>\n]+)>|(?<link>(?:[^\s()]|\([^\s()]*\))+))(?:\s+[""'][^\n]*?[""'])?\s*\)")]
        private static partial Regex Embeds();

        // Properties of the note, they do not belong to the text
        [GeneratedRegex(@"\A---[ \t]*\n(?:.*\n)*?---[ \t]*(?:\n\s*|\z)")]
        private static partial Regex Properties();

        public static ObsidianNote Read(ObsidianVault vault, ObsidianFile file)
        {
            var text = File.ReadAllText(file.Path).Replace("\r\n", "\n").Replace('\r', '\n');
            text = Properties().Replace(text, "");

            var images = new List<string>();
            var skipped = new List<string>();
            foreach (Match match in Embeds().Matches(text))
            {
                var isWiki = match.Groups["wiki"].Success;
                var link = isWiki ? match.Groups["wiki"].Value.Split('|', '#')[0].Trim().TrimEnd('\\') : match.Groups["link"].Value;
                var isOnline = link.Contains("://");
                if (!isWiki && !isOnline) link = Uri.UnescapeDataString(link);

                var extension = Path.GetExtension(link).ToLowerInvariant();
                var found = !isOnline && imageExtensions.Contains(extension) ? vault.Find(link, file) : null;
                if (found is not null) images.Add(found.Path);
                // Notes, sounds and videos can be embedded in the same way
                else if (isOnline || imageExtensions.Contains(extension) || otherImageExtensions.Contains(extension)) skipped.Add(link);
            }
            return new ObsidianNote(text, images.Distinct().ToArray(), skipped.Distinct().ToArray());
        }
    }
}
