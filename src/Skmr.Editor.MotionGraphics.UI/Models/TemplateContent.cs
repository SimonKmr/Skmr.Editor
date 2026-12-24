using Skmr.Editor.MotionGraphics.Elements;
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

        public string Text { get; } = text;

        /// <summary>Path of the file</summary>
        public string Picture { get; } = picture;

        /// <returns>The same layer if it does not contain placeholders</returns>
        public Layer Fill(Project project, Layer layer)
        {
            if (!layer.Properties.OfType<SettingProperty>().Any(HasPlaceholder)) return layer;

            var json = Project.SaveLayer(layer);
            var source = json.ToString();
            if (filled.TryGetValue(layer, out var old) && old.Source == source) return old.Layer;

            var result = project.LoadLayer(json);
            foreach (var setting in result.Properties.OfType<SettingProperty>().Where(HasPlaceholder))
            {
                setting.Value = ((string)setting.Value!).Replace(TextPlaceholder, Text).Replace(PicturePlaceholder, Picture);
            }
            filled.AddOrUpdate(layer, new FilledLayer(source, result));
            return result;
        }

        private static bool HasPlaceholder(SettingProperty setting)
            => setting.Value is string value && (value.Contains(TextPlaceholder) || value.Contains(PicturePlaceholder));
    }
}
