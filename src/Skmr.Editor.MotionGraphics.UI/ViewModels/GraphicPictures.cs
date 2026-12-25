using Avalonia.Media.Imaging;
using SkiaSharp;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.MotionGraphics.UI.Videos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>Small pictures of motion graphics with their content, which are drawn in the background</summary>
    public class GraphicPictures(DocumentViewModel document)
    {
        private const int MaximumPictures = 200;
        private const float Width = 320;

        // null if it can not be drawn
        private readonly Dictionary<string, Bitmap?> pictures = [];
        private readonly Dictionary<PlanContent, string> waiting = [];

        // The last one is shown until the new one is ready
        private readonly Dictionary<PlanContent, Bitmap> shown = [];
        private readonly Dictionary<Composition, string> states = [];
        private bool isDrawing;

        /// <summary>A picture is ready</summary>
        public event Action? Loaded;

        /// <summary>Has to be called after the project was changed.</summary>
        public void Update() => states.Clear();

        /// <returns>null as long as there is none</returns>
        public Bitmap? Get(PlanContent content)
        {
            var project = document.Project;
            if (project.FindTemplate(content.Source) is not Composition template) return null;
            // Other graphics in it are not a part of it, therefore they only appear after the next change
            if (!states.TryGetValue(template, out var state)) states[template] = state = $"{project.Width} {project.Height} {project.Fps} {Project.SaveComposition(template)}";
            var key = $"{state}\n{content.Text}\n{content.Picture}";
            if (pictures.TryGetValue(key, out var picture)) return picture;
            waiting[content] = key;
            if (!isDrawing) _ = Draw();
            return shown.GetValueOrDefault(content);
        }

        private async Task Draw()
        {
            isDrawing = true;
            // Several ones are usually needed at the same time
            await Task.Yield();
            while (waiting.Count > 0)
            {
                var items = waiting.ToArray();
                waiting.Clear();
                // A copy, so that the editor does not have to wait for videos in the graphics
                var text = document.Project.Save();
                var results = await Task.Run(() =>
                {
                    var copy = Project.Load(text);
                    return items.Select(x => (Content: x.Key, Key: x.Value, Picture: Create(copy, x.Key))).ToArray();
                });
                if (pictures.Count + results.Length > MaximumPictures)
                {
                    pictures.Clear();
                    shown.Clear();
                }
                foreach (var (content, key, picture) in results)
                {
                    pictures[key] = picture;
                    if (picture is not null) shown[content] = picture;
                }
                Loaded?.Invoke();
            }
            isDrawing = false;
        }

        private static Bitmap? Create(Project project, PlanContent content)
        {
            try
            {
                if (project.FindTemplate(content.Source) is not Composition template) return null;
                var scale = Math.Min(1, Width / project.Width);
                using var surface = SKSurface.Create(new SKImageInfo(Math.Max(1, (int)(project.Width * scale)), Math.Max(1, (int)(project.Height * scale))));
                surface.Canvas.Scale(scale);
                // Most graphics are complete in the middle
                project.CreateSequence(template, new TemplateContent(content.Text, content.Picture)).DrawOn(template.Length / 2, surface.Canvas);
                surface.Canvas.DrawColor(new SKColor(0x1C, 0x1C, 0x1C), SKBlendMode.DstOver);
                using var image = surface.Snapshot();
                return Thumbnail.Create(image);
            }
            catch (Exception)
            {
                // A missing video for example, the area for motion graphics shows the reason
                return null;
            }
        }
    }
}
