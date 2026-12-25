using Skmr.Editor.MotionGraphics.UI.Files;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>The motion graphics of the project, and whether one of them or the video is edited</summary>
    public class CompositionsViewModel
    {
        private readonly DocumentViewModel document;
        private readonly ScriptBlocksViewModel blocks;

        // The edited graphic while another area shows the video
        private string? interrupted;

        private Project Project => document.Project;

        /// <summary>The motion graphics, there is always at least one</summary>
        public IReadOnlyList<Composition> All => Project.Templates;
        public Composition Current => Project.Current;
        public bool IsVideo => Current == Project.Main;

        public CompositionsViewModel(DocumentViewModel document, ScriptBlocksViewModel blocks)
        {
            this.document = document;
            this.blocks = blocks;
            document.Opened += () => interrupted = null;
        }

        /// <param name="content">What the placeholders show, null for the first block of the script that uses it</param>
        public void Open(Composition composition, TemplateContent? content = null)
        {
            interrupted = null;
            if (composition == Current && content is null) return;
            document.OpenComposition(composition, composition == Project.Main ? null : content ?? blocks.FindContent(composition));
        }

        /// <summary>Shows the video for another area.</summary>
        public void Interrupt()
        {
            if (IsVideo) return;
            var composition = Current;
            Open(Project.Main);
            // It can get another name when it is closed
            interrupted = composition.Name;
        }

        /// <summary>Opens the graphic again that was edited before <see cref="Interrupt"/>, or the first one.</summary>
        public void Continue()
        {
            var composition = interrupted is null ? null : Project.FindTemplate(interrupted);
            interrupted = null;
            if (composition is not null || IsVideo) Open(composition ?? Project.Templates[0]);
        }

        /// <summary>Another project was opened while graphics are edited. It is not announced, because that happens afterwards.</summary>
        internal void OpenFirst() => Project.Open(Project.Templates[0], blocks.FindContent(Project.Templates[0]));

        /// <returns>The only composition that was changed by undo or redo, null if there are several</returns>
        public Composition? FindRestored(Project old)
        {
            if (!old.Templates.Select(x => x.Name).SequenceEqual(Project.Templates.Select(x => x.Name))
                || (old.Width, old.Height, old.Fps) != (Project.Width, Project.Height, Project.Fps)) return null;

            var changed = All.Where((x, i) => DocumentViewModel.SaveContent(x) != DocumentViewModel.SaveContent(old.Templates[i])).ToList();
            if (Project.SaveTracks(Project.Main).ToString() != Project.SaveTracks(old.Main).ToString()) changed.Add(Project.Main);
            return changed.Count == 1 ? changed[0] : null;
        }

        public void Create()
        {
            // It can be the frame rate
            document.CompleteInput();
            Add(Project.CreateGraphic());
        }

        public void Duplicate()
        {
            document.CompleteInput();
            Add(Project.LoadComposition(Project.SaveComposition(Current), Project.GetFreeName(Current.Name)));
        }

        private void Add(Composition composition)
        {
            Project.Templates.Add(composition);
            document.Commit();
            Open(composition);
        }

        /// <summary>The compositions that can be used in the current one</summary>
        public IEnumerable<Composition> Insertable => Project.Templates.Where(x => Project.CanContain(Current, x));

        /// <summary>The layers in which the graphic is used</summary>
        public IEnumerable<(Composition Parent, Layer Layer, Graphic Graphic)> GetUses(Composition composition)
            => Project.Graphics.Where(x => x.Graphic.Composition == composition.Name);

        /// <summary>Also deletes the layers that show it. The blocks of the script that use it do not become a graphic anymore.</summary>
        public void Delete()
        {
            if (IsVideo || All.Count == 1) return;
            document.CompleteInput();
            var composition = Current;
            // Another one can get the same name later
            foreach (var block in BlockKinds.All.Where(IsUsedFor)) Project.BlockTemplates[block] = "";
            foreach (var (key, _) in Project.ItemTemplates.Where(x => x.Value == composition.Name).ToArray()) Project.ItemTemplates.Remove(key);
            foreach (var contents in Project.Plan.Entries.Select(x => x.Contents))
            {
                foreach (var (column, _) in contents.Where(x => x.Value.Kind == PlanContentKind.Graphic && x.Value.Source == composition.Name).ToArray()) contents.Remove(column);
            }
            Project.Plan.Unused.Remove(PlanMaterial.GetGraphic(composition.Name));
            foreach (var (parent, layer, _) in GetUses(composition).ToArray()) parent.Layers.Remove(layer);
            var index = Project.Templates.IndexOf(composition);
            Project.Templates.RemoveAt(index);
            var next = Project.Templates[Math.Min(index, All.Count - 1)];
            Project.Open(next, blocks.FindContent(next));
            Project.UpdateClips();
            document.Commit();
            document.NotifyOpened();
        }

        /// <summary>Everything that uses the graphic keeps using it.</summary>
        public void Rename(Composition composition, string name)
        {
            name = name.Trim();
            if (!Project.Templates.Contains(composition) || name == "" || name == composition.Name) return;
            document.Commit();
            var old = composition.Name;
            name = Project.GetFreeName(name);
            foreach (var block in BlockKinds.All.Where(x => blocks.GetBlockTemplate(x) == old)) Project.BlockTemplates[block] = name;
            foreach (var (key, _) in Project.ItemTemplates.Where(x => x.Value == old).ToArray()) Project.ItemTemplates[key] = name;
            foreach (var (_, _, graphic) in GetUses(composition).ToArray()) graphic.Composition = name;
            foreach (var contents in Project.Plan.Entries.Select(x => x.Contents))
            {
                foreach (var (column, content) in contents.Where(x => x.Value.Kind == PlanContentKind.Graphic && x.Value.Source == old).ToArray()) contents[column] = content with { Source = name };
            }
            if (Project.Plan.Unused.Remove(PlanMaterial.GetGraphic(old))) Project.Plan.Unused.Add(PlanMaterial.GetGraphic(name));
            composition.Name = name;
            document.Commit();
            document.Notify(Change.Structure);
        }

        /// <param name="block">See <see cref="BlockKinds"/></param>
        public bool IsUsedFor(string block) => !IsVideo && blocks.GetBlockTemplate(block) == Current.Name;

        /// <summary>Uses the graphic for all blocks of a kind, or for none of them.</summary>
        public void SetUsedFor(string block, bool isUsed)
        {
            if (IsVideo) return;
            // Now there can be a block that shows what it looks like
            blocks.SetBlockTemplate(block, isUsed ? Current.Name : "");
            if (Project.Content is not null || blocks.FindContent(Current) is not TemplateContent content) return;
            Project.Open(Current, content);
            document.Notify(Change.All);
        }
    }
}
