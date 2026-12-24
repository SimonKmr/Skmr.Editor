using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.Sequences;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    public class Project
    {
        public const int MaximumSize = 8192;
        public const int MaximumLength = 1_000_000;

        private const int Version = 1;
        private static readonly JsonSerializer serializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            Converters = { new StringEnumConverter() },
        });

        public int Width { get; set; } = 1920;
        public int Height { get; set; } = 1080;
        public int Fps { get; set; } = 60;

        public Workspace Workspace { get; set; } = Workspace.General;

        /// <summary>In frames</summary>
        public int Length { get; set; } = 300;

        /// <summary>The first layer is in front</summary>
        public List<Layer> Layers { get; } = [];

        /// <summary>What is said in the video, as Markdown</summary>
        public string Script { get; set; } = "";

        /// <summary>Paths of the pictures that are shown in the script</summary>
        public List<string> Images { get; } = [];

        /// <summary>Paths of the recordings that belong to the project</summary>
        public List<string> Videos { get; } = [];

        public Layer CreateLayer(string type) => new(type, ElementFactory.Create(type, Width, Height)) { End = Length };

        public Sequence CreateSequence()
        {
            var sequence = new Sequence(Width, Height) { EndFrame = Length };
            foreach (var layer in Enumerable.Reverse(Layers))
            {
                if (layer.Element is Video video)
                {
                    video.FirstFrame = layer.Start;
                    video.Fps = Fps;
                }
                sequence.Add(layer);
            }
            return sequence;
        }

        #region Serialization

        public string Save() => new JObject
        {
            ["version"] = Version,
            ["workspace"] = Workspace.ToString(),
            ["script"] = Script,
            ["images"] = new JArray(Images),
            ["width"] = Width,
            ["height"] = Height,
            ["fps"] = Fps,
            ["length"] = Length,
            ["layers"] = new JArray(Layers.Select(SaveLayer)),
            ["videos"] = new JArray(Videos),
        }.ToString();

        public static JObject SaveLayer(Layer layer) => new()
        {
            ["type"] = layer.Type,
            ["name"] = layer.Name,
            ["visible"] = layer.IsVisible,
            ["start"] = layer.Start,
            ["end"] = layer.End,
            ["properties"] = new JObject(layer.Properties.Select(x => new JProperty(x.Name, SaveProperty(x)))),
        };

        /// <exception cref="FormatException">The text is not a project</exception>
        public static Project Load(string text)
        {
            try
            {
                var json = JObject.Parse(text);
                var version = Get<int>(json, "version");
                if (version != Version) throw new FormatException($"Version {version} of the project file is not supported");

                var project = new Project
                {
                    Width = Math.Clamp(Get<int>(json, "width"), 1, MaximumSize),
                    Height = Math.Clamp(Get<int>(json, "height"), 1, MaximumSize),
                    Fps = Math.Clamp(Get<int>(json, "fps"), 1, 1000),
                    Length = Math.Clamp(Get<int>(json, "length"), 1, MaximumLength),
                };
                foreach (var layer in Get<JArray>(json, "layers")) project.Layers.Add(project.LoadLayer(layer));
                // Older projects do not contain a workspace, newer ones can contain one that does not exist here
                if (Enum.TryParse<Workspace>((string?)json["workspace"], out var workspace) && Enum.IsDefined(workspace)) project.Workspace = workspace;
                // Older projects do not contain a script
                project.Script = (string?)json["script"] ?? "";
                if (json["images"] is not null) project.Images.AddRange(Get<string[]>(json, "images"));
                // Older projects do not contain videos
                if (json["videos"] is not null) project.Videos.AddRange(Get<string[]>(json, "videos"));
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
                    ["easing"] = x.Easing.ToString(),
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
                        Easing = Enum.Parse<Easing>(Get<string>(x, "easing")),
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

        private static T Get<T>(JToken json, string name)
        {
            if (json is not JObject || json[name] is not JToken value) throw new FormatException($"{name} is missing in the project");
            return value.ToObject<T>(serializer) ?? throw new FormatException($"{name} is empty in the project");
        }

        #endregion
    }
}
