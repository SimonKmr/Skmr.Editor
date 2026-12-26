using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace Skmr.Editor.Material.App.ViewModels
{
    /// <summary>
    /// What the program remembers for this user. Everything about the files themselves is saved next to them.
    /// The program can be open more than once, therefore the file is read again before it is changed.
    /// </summary>
    public class Settings
    {
        private readonly string path;
        private readonly List<string> folders = [];

        // The last change could not be written, what is in the file is older
        private bool isUnsaved;

        // Otherwise the default ones would replace the ones in the file
        private bool areLayoutsKnown;

        public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Skmr.Editor", "material.json");

        /// <summary>The folders of the library</summary>
        public IReadOnlyList<string> Folders => folders;

        /// <summary>The ones when the program was started, null for the default ones</summary>
        public JsonNode? Layouts { get; private set; }

        private Settings(string path) => this.path = path;

        /// <summary>Begins with nothing if the file is missing or damaged. A damaged one is kept with another name.</summary>
        public static Settings Load(string path)
        {
            var result = new Settings(path);
            // Another program can use the file for a moment
            for (int i = 0; i < 5; i++)
            {
                if (result.Read(out var json) is null)
                {
                    result.Layouts = json?["layouts"]?.DeepClone();
                    result.areLayoutsKnown = true;
                    break;
                }
                Thread.Sleep(50);
            }
            return result;
        }

        /// <summary>Another window of the program can have changed them.</summary>
        /// <returns>Why it is not possible, null without problems</returns>
        public string? ReadFolders() => Read(out _);

        /// <param name="json">null if the file is missing or damaged</param>
        private string? Read(out JsonObject? json)
        {
            json = null;
            try
            {
                if (!File.Exists(path)) return null;
                json = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException();
                var found = new List<string>();
                foreach (var folder in json["folders"] as JsonArray ?? [])
                {
                    if (folder is JsonValue value && value.TryGetValue<string>(out var name) && Path.IsPathFullyQualified(name)) found.Add(name);
                }
                if (isUnsaved) return null;
                folders.Clear();
                folders.AddRange(found);
                return null;
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
            {
                json = null;
                return TryMove(path, path + ".damaged");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "The settings can not be read: " + e.Message;
            }
        }

        /// <returns>Why they were not changed or saved, null without problems</returns>
        public string? ChangeFolders(Action<List<string>> change)
        {
            // Without knowing the old ones they would be lost
            if (Read(out var json) is string error) return error;
            change(folders);
            return Write(json?["layouts"]);
        }

        /// <returns>Why it is not possible, null without problems</returns>
        public string? SaveLayouts(JsonNode layouts)
        {
            if (Read(out var json) is string error) return error;
            return Write(areLayoutsKnown ? layouts : json?["layouts"]);
        }

        // An existing file is only replaced when the new one is complete
        private string? Write(JsonNode? layouts)
        {
            var json = new JsonObject { ["folders"] = JsonSerializer.SerializeToNode(folders), ["layouts"] = layouts?.DeepClone() };
            isUnsaved = true;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".part", json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(path + ".part", path, true);
                isUnsaved = false;
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "The settings can not be saved: " + e.Message;
            }
        }

        private static string? TryMove(string from, string to)
        {
            try
            {
                File.Move(from, to, true);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "The settings are damaged: " + e.Message;
            }
        }
    }
}
