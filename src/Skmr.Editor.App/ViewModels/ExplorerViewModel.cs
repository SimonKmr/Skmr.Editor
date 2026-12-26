using Avalonia.Media.Imaging;
using SkiaSharp;
using Skmr.Editor.App.Models;
using Skmr.Editor.Data.Notes;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Videos;
using Skmr.Editor.Material.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.App.ViewModels
{
    public enum ExplorerKind { MotionGraphics, Videos, Audio, Pictures }

    /// <summary>Something that can become a clip</summary>
    /// <param name="Source">Path of the file, or name of the motion graphic</param>
    /// <param name="Segment">Only this part of the file, null for all of it</param>
    public record ExplorerItem(ExplorerKind Kind, string Name, string Source, TimeNote? Segment = null);

    /// <summary>Everything in the project that can be added to the video</summary>
    public class ExplorerViewModel
    {
        private readonly DocumentViewModel document;
        private readonly FilesViewModel files;
        private readonly MediaViewModel media;
        private readonly ScriptBlocksViewModel blocks;
        private readonly NotesViewModel notes;
        private readonly Dictionary<string, Bitmap> graphics = [];
        private string? drawn;
        private bool isDrawing;
        private bool isActive;

        public IReadOnlyList<ExplorerItem> Items { get; private set; } = [];

        /// <summary>Whether the script contains blocks that become graphics</summary>
        public bool HasScriptGraphics { get; private set; }

        /// <summary><see cref="Items"/> or <see cref="HasScriptGraphics"/> changed</summary>
        public event Action? ItemsChanged;

        /// <summary>A picture or a length was loaded</summary>
        public event Action? Loaded;

        /// <summary>The pictures are only updated while they are visible</summary>
        public bool IsActive
        {
            get => isActive;
            set
            {
                if (value && !isActive) media.Retry();
                isActive = value;
                Update();
            }
        }

        public ExplorerViewModel(DocumentViewModel document, FilesViewModel files, MediaViewModel media, ScriptBlocksViewModel blocks, NotesViewModel notes)
        {
            this.document = document;
            this.files = files;
            this.media = media;
            this.blocks = blocks;
            this.notes = notes;
            notes.Changed += Update;
            media.Changed += () => Loaded?.Invoke();
            // The files are read again
            document.Opened += () => Items = [];
            document.Changed += change =>
            {
                if (change.HasFlag(Change.Structure)) Update();
            };
        }

        private void Update()
        {
            if (!isActive) return;
            var items = document.Project.Templates.Select(x => new ExplorerItem(ExplorerKind.MotionGraphics, x.Name, x.Name)).Concat(
                from file in files.CollectionFiles
                where file.Kind is FileKind.Video or FileKind.Audio or FileKind.Picture
                let kind = file.Kind switch { FileKind.Video => ExplorerKind.Videos, FileKind.Audio => ExplorerKind.Audio, _ => ExplorerKind.Pictures }
                orderby kind
                // The segments follow their file
                from item in notes.Get(file.Path).Times.Where(x => x.IsSegment).Select(x => new ExplorerItem(kind, x.Name, file.Path, x)).Prepend(new(kind, file.Name, file.Path))
                select item).ToArray();
            var hasScriptGraphics = blocks.GetGraphics().Any();
            if (!items.SequenceEqual(Items) || hasScriptGraphics != HasScriptGraphics)
            {
                media.Retry();
                HasScriptGraphics = hasScriptGraphics;
                Items = items;
                ItemsChanged?.Invoke();
            }
            if (!isDrawing) _ = DrawGraphics();
        }

        /// <returns>The file of the item, null for motion graphics</returns>
        public MediaFile? GetFile(ExplorerItem item) => item.Kind == ExplorerKind.MotionGraphics ? null : media.Get(item.Source);

        public Bitmap? GetPicture(ExplorerItem item) => GetFile(item) is not MediaFile file ? graphics.GetValueOrDefault(item.Source)
            : item.Segment is { } segment && file.Kind == FileKind.Video ? media.GetFrame(file, segment) : file.Picture;

        public TimeSpan? GetDuration(ExplorerItem item) => item.Segment is { End: TimeSpan end } segment ? end - segment.Start : GetFile(item) is MediaFile file ? file.Duration
            : document.Project.FindTemplate(item.Source) is Composition graphic ? TimeSpan.FromSeconds(graphic.Length / (double)document.Project.Fps) : null;

        // In the background with a copy of the project, so that the editor does not have to wait for videos in the graphics
        private async Task DrawGraphics()
        {
            isDrawing = true;
            while (isActive)
            {
                var project = document.Project;
                var state = $"{project.Files.FirstOrDefault(x => FileKinds.Get(x) == FileKind.Picture)} {project.Width} {project.Height} {project.Fps} " + string.Concat(project.Templates.Select(x => Project.SaveComposition(x).ToString()));
                if (state == drawn) break;
                drawn = state;

                var text = project.Save();
                var pictures = await Task.Run(() =>
                {
                    var copy = Project.Load(text);
                    var picture = copy.Files.FirstOrDefault(x => FileKinds.Get(x) == FileKind.Picture) ?? "";
                    return copy.Templates.Select(x => (x.Name, Picture: DrawGraphic(copy, x, new TemplateContent(x.Name, picture)))).ToArray();
                });
                graphics.Clear();
                foreach (var (name, picture) in pictures)
                {
                    if (picture is not null) graphics[name] = picture;
                }
                Loaded?.Invoke();
            }
            isDrawing = false;
        }

        private static Bitmap? DrawGraphic(Project project, Composition graphic, TemplateContent content)
        {
            try
            {
                var scale = Math.Min(1, 320f / project.Width);
                using var surface = SKSurface.Create(new SKImageInfo(Math.Max(1, (int)(project.Width * scale)), Math.Max(1, (int)(project.Height * scale))));
                surface.Canvas.Scale(scale);
                // Most graphics are complete in the middle
                project.CreateSequence(graphic, content).DrawOn(graphic.Length / 2, surface.Canvas);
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
