using Skmr.Editor.MotionGraphics.Elements;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>
    /// What a template shows. It replaces the placeholders in the texts and paths of the layers, the template itself stays as it is.
    /// </summary>
    public class TemplateContent(string text, string picture = "")
    {
        public const string TextPlaceholder = "{text}";
        public const string PicturePlaceholder = "{picture}";

        // Layers keep their opened files, therefore they are only created again after a change
        private readonly ConditionalWeakTable<Layer, FilledLayer> filled = [];

        private record FilledLayer(string Source, Layer Layer);

        /// <summary>The layers that were created by <see cref="Fill"/></summary>
        public IEnumerable<Layer> Copies => filled.Select(x => x.Value.Layer);

        public string Text { get; private set; } = text;

        /// <summary>Path of the file</summary>
        public string Picture { get; private set; } = picture;

        /// <summary>Only the layers that show it are created again.</summary>
        public void Change(string text, string picture) => (Text, Picture) = (text, picture);

        /// <param name="isCopy">
        /// Elements that keep an opened file are copied as well, because it can only be at one place at once.
        /// </param>
        /// <returns>The same layer if it does not contain placeholders</returns>
        public Layer Fill(Project project, Layer layer, bool isCopy = false)
        {
            if (!(isCopy && layer.Element is IReleasable) && !layer.Properties.OfType<SettingProperty>().Any(HasPlaceholder)) return layer;

            var json = Project.SaveLayer(layer);
            var source = Insert(json.ToString());
            if (filled.TryGetValue(layer, out var old) && old.Source == source) return old.Layer;
            (old?.Layer.Element as IReleasable)?.Release();

            var result = project.LoadLayer(json);
            foreach (var setting in result.Properties.OfType<SettingProperty>().Where(HasPlaceholder))
            {
                setting.Value = Insert((string)setting.Value!);
            }
            filled.AddOrUpdate(layer, new FilledLayer(source, result));
            return result;
        }

        private string Insert(string value) => value.Replace(TextPlaceholder, Text).Replace(PicturePlaceholder, Picture);

        /// <summary>Whether the content can be seen in the composition</summary>
        public static bool IsUsed(Composition composition, string placeholder)
            => composition.Layers.SelectMany(x => x.Properties).OfType<SettingProperty>().Any(x => x.Value is string value && value.Contains(placeholder));

        private static bool HasPlaceholder(SettingProperty setting)
            => setting.Value is string value && (value.Contains(TextPlaceholder) || value.Contains(PicturePlaceholder));
    }
}
