using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Skmr.Editor.Material.App.ViewModels
{
    /// <summary>What the program remembers for this user. Everything about the files themselves is saved next to them.</summary>
    public class Settings
    {
        private readonly string path;

        public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Skmr.Editor", "material.json");

        /// <summary>The folders of the library</summary>
        public List<string> Folders { get; } = [];

        /// <summary>null for the default ones</summary>
        public JsonNode? Layouts { get; set; }

        private Settings(string path) => this.path = path;

        /// <summary>Begins with nothing if the file is missing or damaged. A damaged one is kept with another name.</summary>
        public static Settings Load(string path)
        {
            var result = new Settings(path);
            try
            {
                if (!File.Exists(path)) return result;
                var json = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException();
                foreach (var folder in json["folders"] as JsonArray ?? [])
                {
                    if (folder is JsonValue value && value.TryGetValue<string>(out var name) && Path.IsPathFullyQualified(name)) result.Folders.Add(name);
                }
                result.Layouts = json["layouts"]?.DeepClone();
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
            {
                TryMove(path, path + ".damaged");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return result;
        }

        /// <summary>An existing file is only replaced when the new one is complete.</summary>
        /// <returns>Why it is not possible, null without problems</returns>
        public string? Save()
        {
            var json = new JsonObject { ["folders"] = JsonSerializer.SerializeToNode(Folders), ["layouts"] = Layouts?.DeepClone() };
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".part", json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(path + ".part", path, true);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "The settings can not be saved: " + e.Message;
            }
        }

        private static void TryMove(string from, string to)
        {
            try
            {
                File.Move(from, to, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
