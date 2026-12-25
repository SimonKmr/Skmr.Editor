using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.App.Models
{
    public enum PlanContentKind { Nothing, Graphic, File, Webcam }

    /// <summary>What a column of the plan shows during a passage</summary>
    /// <param name="Source">Path of the file, or name of the motion graphic</param>
    /// <param name="Text">For motion graphics, like <paramref name="Picture"/></param>
    /// <param name="Start">In the video, in seconds</param>
    /// <param name="End">Like <paramref name="Start"/>, nothing behind it is shown. null if it can be as long as needed</param>
    public record PlanContent(PlanContentKind Kind, string Source = "", string Text = "", string Picture = "", double Start = 0, double? End = null);

    /// <summary>Only decides what is there as long as nothing was chosen, and how high the track is. Both can show everything.</summary>
    public enum PlanColumnKind { Graphic, Picture }

    /// <summary>Becomes a track of the video</summary>
    public class PlanColumn(int id, string name, PlanColumnKind kind)
    {
        public int Id => id;
        public string Name { get; set; } = name;
        public PlanColumnKind Kind => kind;
    }

    /// <summary>What was chosen for a passage</summary>
    public class PlanEntry(string text)
    {
        /// <summary>Of the passage when something was chosen the last time, finds it again after the script was changed</summary>
        public string Text { get; set; } = text;

        /// <summary>Number of the passage, only to distinguish the ones with the same text</summary>
        public int Passage { get; set; }

        /// <summary>By the id of the column</summary>
        public Dictionary<int, PlanContent> Contents { get; } = [];
    }

    /// <summary>All times are in seconds.</summary>
    /// <param name="Pause">Between two passages</param>
    /// <param name="SectionPause">Before a passage with a heading</param>
    /// <param name="LongestShot">Without another picture</param>
    /// <param name="FillsGaps">Shows other videos where nothing was chosen</param>
    /// <param name="LowersMusic">While someone speaks</param>
    public record PlanSettings(double Pause, double SectionPause, double LongestShot, bool FillsGaps, bool LowersMusic)
    {
        public const double MaximumPause = 3;
        public const double MinimumShot = 1;
        public const double MaximumShot = 20;

        /// <summary>The first one is the default</summary>
        public static IReadOnlyList<(string Name, PlanSettings Settings)> Presets { get; } =
        [
            ("Video essay", new(0.4, 1.2, 6, true, true)),
            ("Calm", new(0.8, 2, 10, true, true)),
            ("Fast", new(0.1, 0.5, 3, true, true)),
        ];
    }

    /// <summary>How the script becomes a video: what is shown during its passages, and which material can be used.</summary>
    public class Plan
    {
        /// <summary>Each one covers the ones after it</summary>
        public List<PlanColumn> Columns { get; } = [new(1, "Motion graphic", PlanColumnKind.Graphic), new(2, "Picture", PlanColumnKind.Picture)];

        /// <summary>Also of passages that do not exist anymore, they can come back.</summary>
        public List<PlanEntry> Entries { get; } = [];

        public PlanSettings Settings { get; set; } = PlanSettings.Presets[0].Settings;
        public PlanRules Rules { get; set; } = RulePresets.All[0];

        /// <summary>What must not be used unless it was chosen for a passage, see <see cref="PlanMaterial"/></summary>
        public HashSet<string> Unused { get; } = [];

        public PlanColumn AddColumn(string name, PlanColumnKind kind)
        {
            // Never the one of a removed column, whose contents still exist
            var id = Columns.Select(x => x.Id).Concat(Entries.SelectMany(x => x.Contents.Keys)).DefaultIfEmpty(0).Max() + 1;
            var column = new PlanColumn(id, name, kind);
            // A graphic has to be visible above the pictures
            Columns.Insert(kind == PlanColumnKind.Graphic ? 0 : Columns.Count, column);
            return column;
        }

        /// <returns>What was chosen for every passage, null if nothing was</returns>
        public PlanEntry?[] Match(IReadOnlyList<string> passages)
        {
            // Finds them like the takes, so that both always belong to the same passage
            var recordings = Entries.Select(x =>
            {
                var recording = new Recording { Passage = x.Passage };
                recording.Takes.Add(recording.Used = new Take("", 1, x.Text, 0));
                return recording;
            }).ToArray();
            return [.. RecordingMatcher.Match(passages, recordings).Select(x => x is null ? null : Entries[Array.IndexOf(recordings, x)])];
        }

        #region Serialization

        /// <returns>null if nothing was changed</returns>
        public JObject? Save()
        {
            var json = Create();
            return JToken.DeepEquals(json, new Plan().Create()) ? null : json;
        }

        private JObject Create() => new()
        {
            ["columns"] = new JArray(Columns.Select(x => new JObject { ["id"] = x.Id, ["name"] = x.Name, ["kind"] = x.Kind.ToString() })),
            ["passages"] = new JArray(Entries.Where(x => x.Contents.Count > 0).Select(x => new JObject
            {
                ["passage"] = x.Passage,
                ["text"] = x.Text,
                ["contents"] = new JArray(x.Contents.OrderBy(y => y.Key).Select(y => SaveContent(y.Key, y.Value))),
            })),
            ["pause"] = Settings.Pause,
            ["sectionPause"] = Settings.SectionPause,
            ["longestShot"] = Settings.LongestShot,
            ["fillsGaps"] = Settings.FillsGaps,
            ["lowersMusic"] = Settings.LowersMusic,
            ["unused"] = new JArray(Unused.Order(StringComparer.Ordinal)),
            ["rules"] = new JObject { ["source"] = Rules.Source, ["text"] = Rules.Text },
        };

        private static JObject SaveContent(int column, PlanContent content)
        {
            var json = new JObject
            {
                ["column"] = column,
                ["kind"] = content.Kind.ToString(),
                ["source"] = content.Source,
                ["text"] = content.Text,
                ["picture"] = content.Picture,
                ["start"] = content.Start,
            };
            if (content.End is double end) json["end"] = end;
            return json;
        }

        public void Load(JToken json)
        {
            T Get<T>(JToken json, string name) => json[name] is JToken value && value.ToObject<T>() is T result ? result : throw new FormatException($"{name} is missing in the plan");
            T GetEnum<T>(JToken json, string name) where T : struct => Enum.Parse<T>(Get<string>(json, name));
            double GetTime(string name, double minimum, double maximum) => Math.Clamp(Get<double>(json, name), minimum, maximum);

            Columns.Clear();
            Columns.AddRange(Get<JArray>(json, "columns").Select(x => new PlanColumn(Get<int>(x, "id"), Get<string>(x, "name"), GetEnum<PlanColumnKind>(x, "kind"))).DistinctBy(x => x.Id));
            Entries.Clear();
            foreach (var x in Get<JArray>(json, "passages"))
            {
                var entry = new PlanEntry(Get<string>(x, "text")) { Passage = Get<int>(x, "passage") };
                foreach (var y in Get<JArray>(x, "contents"))
                {
                    var start = Math.Max(0, Get<double>(y, "start"));
                    // Only segments have an end
                    double? end = y["end"] is null ? null : Get<double>(y, "end");
                    entry.Contents[Get<int>(y, "column")] = new(GetEnum<PlanContentKind>(y, "kind"), Get<string>(y, "source"), Get<string>(y, "text"), Get<string>(y, "picture"), start, end > start ? end : null);
                }
                Entries.Add(entry);
            }
            Settings = new(GetTime("pause", 0, PlanSettings.MaximumPause), GetTime("sectionPause", 0, PlanSettings.MaximumPause),
                GetTime("longestShot", PlanSettings.MinimumShot, PlanSettings.MaximumShot), Get<bool>(json, "fillsGaps"), Get<bool>(json, "lowersMusic"));
            Unused.Clear();
            Unused.UnionWith(Get<string[]>(json, "unused"));
            // Older projects do not contain rules
            Rules = json["rules"] is JObject rules ? new(Get<string>(rules, "source"), Get<string>(rules, "text")) : RulePresets.All[0];
        }

        #endregion
    }

    /// <summary>Names in <see cref="Plan.Unused"/>, files are used with their path</summary>
    public static class PlanMaterial
    {
        public const string Voice = "voice";
        public const string Webcam = "webcam";

        public static string GetGraphic(string template) => "graphic:" + template;
    }
}
