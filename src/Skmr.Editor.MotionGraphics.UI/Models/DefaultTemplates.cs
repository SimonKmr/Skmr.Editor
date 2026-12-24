using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.Enums;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>The templates of a new project, so that a script can be used without preparing anything</summary>
    public static class DefaultTemplates
    {
        public const string Title = "Title card";
        public const string Section = "Section card";
        public const string Picture = "Picture";

        private const int Seconds = 5;

        /// <param name="project">Its size and frame rate are used</param>
        public static IReadOnlyList<Composition> Create(Project project) => [CreateTitle(project), CreateSection(project), CreatePicture(project)];

        private static Composition CreateTitle(Project project)
        {
            var (w, h) = (project.Width, project.Height);
            var result = Create(project, Title);

            var text = Add(project, result, nameof(Text), "Title");
            Set(text, nameof(Text.SourceText), TemplateContent.TextPlaceholder);
            Set(text, nameof(Text.FontWeight), FontWeight.Bold);
            Set(text, nameof(Text.TextSize), h / 8f);
            Set(text, nameof(Text.MaximumWidth), w * 0.85f);
            Animate(project, result, text, nameof(Text.Color), [255, 255, 255, 0], [255, 255, 255, 255]);
            var position = text.AnimatedProperties.First(x => x.Name == nameof(Text.Position));
            position.SetKeyframe(0, [w / 2.0, h * 0.53], Easing.EaseOut);
            position.SetKeyframe(project.Fps, [w / 2.0, h / 2.0]);

            var background = Add(project, result, nameof(Gradient), "Background");
            var colors = background.Properties.OfType<ListProperty>().First(x => x.Name == nameof(Gradient.Colors));
            colors.Items[0].SetValue(0, [36, 48, 92, 255]);
            colors.Items[1].SetValue(0, [10, 12, 24, 255]);
            return result;
        }

        private static Composition CreateSection(Project project)
        {
            var (w, h) = (project.Width, project.Height);
            var result = Create(project, Section);

            var text = Add(project, result, nameof(Text), "Heading");
            Set(text, nameof(Text.SourceText), TemplateContent.TextPlaceholder);
            Set(text, nameof(Text.FontWeight), FontWeight.Bold);
            Set(text, nameof(Text.TextSize), h / 12f);
            Set(text, nameof(Text.MaximumWidth), w * 0.85f);
            Animate(project, result, text, nameof(Text.Color), [255, 255, 255, 0], [255, 255, 255, 255]);

            // The video stays visible around it
            var band = Add(project, result, nameof(Solid), "Band");
            band.AnimatedProperties.First(x => x.Name == nameof(Solid.Resolution)).SetValue(0, [w, h / 4.0]);
            Animate(project, result, band, nameof(Solid.Color), [16, 20, 36, 0], [16, 20, 36, 215]);
            return result;
        }

        private static Composition CreatePicture(Project project)
        {
            var result = Create(project, Picture);
            var picture = Add(project, result, nameof(Image), "Picture");
            Set(picture, nameof(Image.ImagePath), TemplateContent.PicturePlaceholder);
            picture.AnimatedProperties.First(x => x.Name == nameof(Image.Size)).SetValue(0, [project.Width * 0.8, project.Height * 0.8]);
            Animate(project, result, picture, nameof(Image.Alpha), [0], [255]);

            // Moves slowly towards the viewer
            var scale = picture.AnimatedProperties.First(x => x.Name == nameof(Image.Scale));
            scale.SetKeyframe(0, [100], Easing.Linear);
            scale.SetKeyframe(result.Length - 1, [108]);
            return result;
        }

        private static Composition Create(Project project, string name) => new(name) { Length = Math.Min(project.Fps * Seconds, Project.MaximumLength) };

        private static Layer Add(Project project, Composition composition, string type, string name)
        {
            var layer = project.CreateLayer(type);
            layer.Name = name;
            layer.End = composition.Length;
            layer.IsExpanded = false;
            composition.Layers.Add(layer);
            return layer;
        }

        private static void Set(Layer layer, string name, object value) => layer.Properties.OfType<SettingProperty>().First(x => x.Name == name).Value = value;

        // Appears and disappears within half a second
        private static void Animate(Project project, Composition composition, Layer layer, string name, double[] hidden, double[] visible)
        {
            var property = layer.AnimatedProperties.First(x => x.Name == name);
            var duration = Math.Max(1, project.Fps / 2);
            property.SetKeyframe(0, hidden, Easing.EaseOut);
            property.SetKeyframe(duration, visible, Easing.Linear);
            property.SetKeyframe(composition.Length - 1 - duration, visible, Easing.EaseIn);
            property.SetKeyframe(composition.Length - 1, hidden);
        }
    }
}
