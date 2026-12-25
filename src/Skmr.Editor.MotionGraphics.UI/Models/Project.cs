using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.Sequences;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    public class Project
    {
        public const int MaximumSize = 8192;
        public const int MaximumLength = 1_000_000;

        // Until version 1 the layers of the video had no tracks
        private const int Version = 2;
        private const string DefaultGraphicName = "Motion graphic";
        private const int DefaultSeconds = 5;
        private static readonly JsonSerializer serializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            Converters = { new StringEnumConverter() },
        });

        public int Width { get; set; } = 1920;
        public int Height { get; set; } = 1080;
        public int Fps { get; set; } = 60;

        public Workspace Workspace { get; set; } = Workspace.General;

        /// <summary>The video, which is exported. It is made of clips that are placed on its tracks.</summary>
        public Composition Main { get; } = new("Video");

        /// <summary>The motion graphics, there is always at least one. With placeholders they can be used for the script.</summary>
        public List<Composition> Templates { get; } = [];

        /// <summary>The composition that is edited, it is not saved which one it is</summary>
        public Composition Current { get; private set; }

        /// <summary>What the placeholders show while a template is edited</summary>
        public TemplateContent? Content { get; private set; }

        /// <summary>Of the current composition, in frames</summary>
        public int Length { get => Current.Length; set => Current.Length = value; }

        /// <summary>Of the current composition, the first one is in front</summary>
        public List<Layer> Layers => Current.Layers;

        /// <summary>The file with the arrangement of the panels, null for the default one. Several projects can use the same.</summary>
        public string? Layout { get; set; }

        /// <summary>What is said in the video, as Markdown</summary>
        public string Script { get; set; } = "";

        /// <summary>Paths of the files that are shown in the script, by their link in the text</summary>
        public Dictionary<string, string> ScriptFiles { get; } = [];

        /// <summary>The folder from which the script was imported</summary>
        public string? ScriptFolder { get; set; }

        /// <summary>The file from which the script was imported, null if it was written in the project</summary>
        public string? ScriptPath { get; set; }

        // Of the imported text, so that a change which was taken back does not count
        private string? scriptHash;

        /// <summary>The script is not the same anymore as when it was imported</summary>
        public bool IsScriptEdited => scriptHash != GetHash(Script);

        public void MarkScriptAsImported() => scriptHash = GetHash(Script);

        private static string GetHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        /// <summary>Name of the template for each kind of block, empty for none</summary>
        public Dictionary<string, string> BlockTemplates { get; } = [];

        /// <summary>Name of the template for single blocks that do not use the one of their kind</summary>
        public Dictionary<string, string> ItemTemplates { get; } = [];

        /// <summary>Paths of the recordings, sounds, pictures and scripts that belong to the project</summary>
        public List<string> Files { get; } = [];

        /// <summary>What was recorded for the script. The ones of passages that do not exist anymore stay, they can come back.</summary>
        public List<Recording> Recordings { get; } = [];

        /// <summary>Used by the director to create the video</summary>
        public Plan Plan { get; } = new();

        public Project()
        {
            Current = Main;
            Templates.AddRange(DefaultTemplates.Create(this));
            Main.Tracks.AddRange(
            [
                new("Motion graphics", TrackKind.Graphic),
                new("Video 2", TrackKind.Video),
                new("Video 1", TrackKind.Video),
                new("Voice", TrackKind.Audio),
                new("Music", TrackKind.Audio),
            ]);
        }

        /// <summary>For things that do not have a length themselves</summary>
        public int DefaultLength => Math.Min(Fps * DefaultSeconds, MaximumLength);

        /// <summary>A new one without layers, it is not added yet</summary>
        public Composition CreateGraphic() => new(GetFreeName(DefaultGraphicName)) { Length = DefaultLength };

        /// <summary>Has to be called after clips were changed.</summary>
        public void UpdateClips() => Main.UpdateClips(DefaultLength);

        /// <param name="content">Only for templates</param>
        public void Open(Composition composition, TemplateContent? content)
        {
            Current = composition;
            Content = content;
        }

        /// <returns>The name itself, or with a number if there already is such a composition</returns>
        public string GetFreeName(string name)
        {
            var result = name;
            for (int i = 2; result == Main.Name || FindTemplate(result) is not null; i++) result = $"{name} {i}";
            return result;
        }

        public Composition? FindTemplate(string name) => Templates.FirstOrDefault(x => x.Name == name);

        /// <summary>All of them, begins with the video</summary>
        public IEnumerable<Composition> Compositions => Templates.Prepend(Main);

        /// <summary>The layers that show another composition, with the one that contains them</summary>
        public IEnumerable<(Composition Parent, Layer Layer, Graphic Graphic)> Graphics
            => from parent in Compositions from layer in parent.Layers where layer.Element is Graphic select (parent, layer, (Graphic)layer.Element);

        /// <summary>Layers that showed a graphic until its end still do so after its length was changed, and none of them is longer than it.</summary>
        public void FitGraphic(Composition parent, Layer layer, int oldLength)
        {
            if (layer.Element is not Graphic graphic || FindTemplate(graphic.Composition) is not Composition source) return;
            var begin = layer.Start - graphic.SourceFrame;
            if (layer.End != begin + oldLength && layer.End <= begin + source.Length) return;
            if (parent != Main)
            {
                layer.End = Math.Max(layer.Start + 1, Math.Min(parent.Length, begin + source.Length));
                return;
            }
            var (minimum, maximum) = Main.GetEndRange(layer);
            // It only grows into the next clip if it already fades into it
            if (Main.GetNext(layer) is Layer next && next.Start >= layer.End) maximum = next.Start;
            layer.End = Math.Clamp(begin + source.Length, minimum, maximum);
        }

        /// <summary>Compositions can not contain themselves, also not through another one.</summary>
        public bool CanContain(Composition parent, Composition child)
        {
            var reached = new HashSet<Composition>();
            bool Contains(Composition composition) => composition == parent || reached.Add(composition)
                && composition.Layers.Select(x => x.Element).OfType<Graphic>().Select(x => FindTemplate(x.Composition)).OfType<Composition>().Any(Contains);
            return !Contains(child);
        }

        public Layer CreateLayer(string type)
        {
            var element = ElementFactory.Create(type, Width, Height);
            if (element is Graphic graphic) graphic.Project = this;
            return new Layer(type, element) { End = Length };
        }

        public Sequence CreateSequence(SequenceContext? context = null) => CreateSequence(Current, Content, context);

        public Sequence CreateSequence(Composition composition, TemplateContent? content, SequenceContext? context = null)
            => CreateSequence(composition, GetLayers(composition, content), context ?? SequenceContext.Default);

        /// <summary>The layers of a composition with its content instead of the placeholders</summary>
        public IEnumerable<Layer> GetLayers(Composition composition, TemplateContent? content) => composition.Layers.Select(x => content?.Fill(this, x) ?? x);

        internal Sequence CreateSequence(Composition composition, IEnumerable<Layer> layers, SequenceContext context)
        {
            var sequence = new Sequence(Width, Height) { EndFrame = composition.Length };
            var inner = context with { Parents = context.Parents.Push(composition) };
            ClipTrack? track = null;
            foreach (var layer in layers.Reverse())
            {
                if (layer.Element is ITimedElement timed) timed.FirstFrame = layer.Start;
                if (layer.Element is Video video)
                {
                    video.Fps = Fps;
                    video.OpenSource = context.OpenVideo;
                }
                if (layer.Element is Graphic graphic) graphic.Context = inner;
                if (layer.Track is null)
                {
                    sequence.Add(layer);
                    continue;
                }
                // The clips are sorted by their tracks
                if (track?.Track != layer.Track) sequence.Add(track = new ClipTrack(layer.Track));
                track.Add(layer);
            }
            return sequence;
        }

        #region Serialization

        public string Save()
        {
            var json = CreateJson();
            if (ScriptPath is not null) json["scriptPath"] = ScriptPath;
            if (scriptHash is not null) json["scriptHash"] = scriptHash;
            if (Layout is not null) json["layout"] = Layout;
            if (Plan.Save() is JObject plan) json["plan"] = plan;
            if (Recordings.Count > 0) json["recordings"] = new JArray(Recordings.Select(SaveRecording));
            return json.ToString();
        }

        private JObject CreateJson() => new()
        {
            ["version"] = Version,
            ["workspace"] = Workspace.ToString(),
            ["script"] = Script,
            ["scriptFiles"] = JObject.FromObject(ScriptFiles),
            ["scriptFolder"] = ScriptFolder,
            ["blockTemplates"] = JObject.FromObject(BlockTemplates),
            ["itemTemplates"] = JObject.FromObject(ItemTemplates),
            ["templates"] = new JArray(Templates.Select(SaveComposition)),
            ["width"] = Width,
            ["height"] = Height,
            ["fps"] = Fps,
            ["tracks"] = SaveTracks(Main),
            ["files"] = new JArray(Files),
        };

        private static JObject SaveRecording(Recording recording) => new()
        {
            ["passage"] = recording.Passage,
            ["script"] = recording.Script,
            ["used"] = recording.Used?.Number,
            ["takes"] = new JArray(recording.Takes.Select(SaveTake)),
        };

        private static JObject SaveTake(Take take)
        {
            var json = new JObject
            {
                ["path"] = take.Path,
                ["number"] = take.Number,
                ["text"] = take.Text,
                ["length"] = take.Length,
                ["start"] = take.Start,
                ["end"] = take.End,
            };
            if (take.Video is not null) json["video"] = take.Video;
            return json;
        }

        private static Recording LoadRecording(JToken json)
        {
            var result = new Recording { Passage = Get<int>(json, "passage"), Script = (string?)json["script"] };
            foreach (var x in Get<JArray>(json, "takes"))
            {
                var take = new Take(Get<string>(x, "path"), Get<int>(x, "number"), Get<string>(x, "text"), Math.Max(0, Get<double>(x, "length"))) { Video = (string?)x["video"] };
                take.Trim(Get<double>(x, "start"), Get<double>(x, "end"));
                result.Takes.Add(take);
            }
            var used = (int?)json["used"];
            result.Used = result.Takes.FirstOrDefault(x => x.Number == used) ?? result.Takes.LastOrDefault();
            return result;
        }

        /// <summary>The whole content of the video</summary>
        public static JArray SaveTracks(Composition video) => new(video.Tracks.Select(track =>
        {
            var json = new JObject
            {
                ["name"] = track.Name,
                ["kind"] = track.Kind.ToString(),
                ["visible"] = track.IsVisible,
            };
            if (!track.IsRippling) json["ripple"] = false;
            json["clips"] = new JArray(video.GetClips(track).Select(SaveLayer));
            return json;
        }));

        private void LoadTracks(JArray tracks)
        {
            Main.Tracks.Clear();
            foreach (var json in tracks)
            {
                var track = new VideoTrack(Get<string>(json, "name"), Enum.Parse<TrackKind>(Get<string>(json, "kind"))) { IsVisible = Get<bool>(json, "visible"), IsRippling = (bool?)json["ripple"] ?? true };
                Main.Tracks.Add(track);
                foreach (var clip in Get<JArray>(json, "clips"))
                {
                    var layer = LoadLayer(clip);
                    layer.Track = track;
                    Main.Layers.Add(layer);
                }
            }
        }

        // The layers become a motion graphic that is as long as the video
        private void LoadOldLayers(JArray layers, int length)
        {
            if (layers.Count == 0) return;
            var graphic = CreateGraphic();
            graphic.Length = length;
            graphic.Layers.AddRange(layers.Select(LoadLayer));
            Templates.Add(graphic);

            var clip = CreateLayer(nameof(Graphic));
            clip.Name = ((Graphic)clip.Element).Composition = graphic.Name;
            clip.Track = Main.Tracks[0];
            clip.End = length;
            Main.Layers.Add(clip);
        }

        public static JObject SaveComposition(Composition composition) => new()
        {
            ["name"] = composition.Name,
            ["length"] = composition.Length,
            ["layers"] = new JArray(composition.Layers.Select(SaveLayer)),
        };

        public Composition LoadComposition(JToken json, string? name = null)
        {
            var result = new Composition(name ?? Get<string>(json, "name")) { Length = Math.Clamp(Get<int>(json, "length"), 1, MaximumLength) };
            foreach (var layer in Get<JArray>(json, "layers")) result.Layers.Add(LoadLayer(layer));
            return result;
        }

        public static JObject SaveLayer(Layer layer)
        {
            var json = new JObject
            {
                ["type"] = layer.Type,
                ["name"] = layer.Name,
                ["visible"] = layer.IsVisible,
                ["start"] = layer.Start,
                ["end"] = layer.End,
                ["properties"] = new JObject(layer.Properties.Select(x => new JProperty(x.Name, SaveProperty(x)))),
            };
            if (layer.Group != 0) json["group"] = layer.Group;
            if (layer.Fade != Easing.Linear) json["fade"] = SaveEasing(layer.Fade);
            if (layer.FadeOut != Easing.Linear) json["fadeOut"] = SaveEasing(layer.FadeOut);
            if (layer.FadeInLength != 0) json["fadeInLength"] = layer.FadeInLength;
            if (layer.FadeOutLength != 0) json["fadeOutLength"] = layer.FadeOutLength;
            return json;
        }

        /// <exception cref="FormatException">The text is not a project</exception>
        public static Project Load(string text)
        {
            try
            {
                var json = JObject.Parse(text);
                var version = Get<int>(json, "version");
                if (version is < 1 or > Version) throw new FormatException($"Version {version} of the project file is not supported");

                var project = new Project
                {
                    Width = Math.Clamp(Get<int>(json, "width"), 1, MaximumSize),
                    Height = Math.Clamp(Get<int>(json, "height"), 1, MaximumSize),
                    Fps = Math.Clamp(Get<int>(json, "fps"), 1, 1000),
                };
                // Older projects do not contain a workspace, newer ones can contain one that does not exist here
                if (Enum.TryParse<Workspace>((string?)json["workspace"], out var workspace) && Enum.IsDefined(workspace)) project.Workspace = workspace;
                // Older projects do not contain templates
                project.Templates.Clear();
                if (json["templates"] is JArray templates) project.Templates.AddRange(templates.Select(x => project.LoadComposition(x)));
                else project.Templates.AddRange(DefaultTemplates.Create(project));

                if (version == 1) project.LoadOldLayers(Get<JArray>(json, "layers"), Math.Clamp(Get<int>(json, "length"), 1, MaximumLength));
                else project.LoadTracks(Get<JArray>(json, "tracks"));
                if (project.Templates.Count == 0) project.Templates.Add(project.CreateGraphic());
                project.UpdateClips();

                // Older projects do not contain a script
                project.Script = (string?)json["script"] ?? "";
                project.ScriptFolder = (string?)json["scriptFolder"];
                project.ScriptPath = (string?)json["scriptPath"];
                project.scriptHash = (string?)json["scriptHash"];
                project.Layout = (string?)json["layout"];
                LoadNames(json["scriptFiles"], project.ScriptFiles);
                LoadNames(json["blockTemplates"], project.BlockTemplates);
                LoadNames(json["itemTemplates"], project.ItemTemplates);
                // Older projects only contain videos, or no files at all
                if ((json["files"] ?? json["videos"])?.ToObject<string[]>(serializer) is string[] files) project.Files.AddRange(files);
                if (json["plan"] is JObject plan) project.Plan.Load(plan);
                if (json["recordings"] is JArray recordings) project.Recordings.AddRange(recordings.Select(LoadRecording).Where(x => x.Used is not null));
                return project;
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidCastException or OverflowException)
            {
                throw new FormatException("The file is not a valid project: " + e.Message, e);
            }
        }

        public Layer LoadLayer(JToken json)
        {
            var layer = CreateLayer(Get<string>(json, "type"));
            layer.Name = Get<string>(json, "name");
            layer.IsVisible = Get<bool>(json, "visible");
            layer.Start = Get<int>(json, "start");
            layer.End = Math.Max(layer.Start + 1, Get<int>(json, "end"));
            layer.Group = (int?)json["group"] ?? 0;
            if (json["fade"] is JToken fade) layer.Fade = LoadEasing(fade);
            if (json["fadeOut"] is JToken fadeOut) layer.FadeOut = LoadEasing(fadeOut);
            layer.FadeInLength = Math.Clamp((int?)json["fadeInLength"] ?? 0, 0, MaximumLength);
            layer.FadeOutLength = Math.Clamp((int?)json["fadeOutLength"] ?? 0, 0, MaximumLength);

            var properties = Get<JObject>(json, "properties");
            foreach (var property in layer.Properties)
            {
                // Properties that did not exist when the file was saved keep their default
                if (properties[property.Name] is JToken value) LoadProperty(property, value);
            }
            return layer;
        }

        private static JToken SaveProperty(PropertyModel property) => property switch
        {
            AnimatedProperty animated => new JObject
            {
                ["value"] = new JArray(animated.Value),
                ["keyframes"] = new JArray(animated.Keyframes.Select(x => new JObject
                {
                    ["frame"] = x.Frame,
                    ["value"] = new JArray(x.Value),
                    ["easing"] = SaveEasing(x.Easing),
                })),
            },
            ListProperty list => new JArray(list.Items.Select(SaveProperty)),
            SettingProperty { Value: object value } => JToken.FromObject(value, serializer),
            _ => JValue.CreateNull(),
        };

        private static void LoadProperty(PropertyModel property, JToken json)
        {
            switch (property)
            {
                case AnimatedProperty animated:
                    animated.Load(Get<double[]>(json, "value"), Get<JArray>(json, "keyframes").Select(x => new KeyframeModel
                    {
                        Frame = Get<int>(x, "frame"),
                        Value = Get<double[]>(x, "value"),
                        Easing = LoadEasing(Get<JToken>(x, "easing")),
                    }));
                    break;
                case ListProperty list:
                    var items = json as JArray ?? throw new FormatException($"{list.Name} has to be a list");
                    list.Resize(items.Count);
                    for (int i = 0; i < items.Count; i++) LoadProperty(list.Items[i], items[i]);
                    break;
                case SettingProperty setting:
                    setting.Value = json.ToObject(setting.Type, serializer);
                    break;
            }
        }

        private static JToken SaveEasing(Easing easing)
            => easing.Name is string name ? name : new JArray(easing.X1, easing.Y1, easing.X2, easing.Y2);

        private static Easing LoadEasing(JToken json)
        {
            if (json is JArray { Count: 4 } handles)
            {
                var values = handles.ToObject<double[]>()!;
                return Easing.Create(values[0], values[1], values[2], values[3]);
            }
            var name = json.Type == JTokenType.String ? (string)json! : json.ToString();
            return Easing.Presets.GetValueOrDefault(name) ?? throw new FormatException($"The easing {name} is unknown");
        }

        private static void LoadNames(JToken? json, Dictionary<string, string> target)
        {
            foreach (var (key, value) in json?.ToObject<Dictionary<string, string>>() ?? []) target[key] = value;
        }

        private static T Get<T>(JToken json, string name)
        {
            if (json is not JObject || json[name] is not JToken value) throw new FormatException($"{name} is missing in the project");
            return value.ToObject<T>(serializer) ?? throw new FormatException($"{name} is empty in the project");
        }

        #endregion
    }
}
