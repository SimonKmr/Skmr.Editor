using Skmr.Editor.UI.Components.Docking;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Skmr.Editor.MotionGraphics.UI.ViewModels
{
    /// <summary>
    /// Where the panels of each area are. A layout is a file of its own that can be used by several projects, the project only contains its path.
    /// Changes are only written to it with <see cref="Save"/>, so that the other projects do not change unexpectedly.
    /// </summary>
    public class LayoutsViewModel
    {
        public const string Extension = "sklayout";
        private const int Version = 1;

        // Of the timeline, there it needs no space for tabs
        private const double FixedHeight = 334;

        private static readonly Dictionary<Area, Func<DockLayout>> defaults = new()
        {
            [Area.Files] = () => new(new DockSplit(false, Fixed(320, PanelIds.FileList), new DockGroup(PanelIds.File)), PanelIds.File),
            [Area.MotionGraphics] = () => new(CreateEditor(Fixed(436, PanelIds.Composition), Fixed(270, PanelIds.Easing), PanelIds.Layers), PanelIds.Layers),
            [Area.Soundbooth] = () => new(new DockSplit(false, Fixed(331, PanelIds.Passages), new DockGroup(PanelIds.Reader), Fixed(340, PanelIds.Takes)), PanelIds.Reader),
            [Area.Director] = () => new(new DockSplit(true,
                new DockSplit(false, Fixed(300, PanelIds.Material), new DockGroup(PanelIds.Plan), Fixed(290, PanelIds.PlanSettings)) { Size = DockSize.Share(1.08) },
                new DockGroup(PanelIds.Example)), PanelIds.Example),
            [Area.NonlinearEditor] = () => new(CreateEditor(Fixed(366, PanelIds.Explorer), Fixed(340, PanelIds.Clip), PanelIds.Timeline), PanelIds.Timeline),
        };

        // Without tabs. They are not saved, but keep the sizes until the program ends
        private readonly DockLayout workspaces = new(new DockGroup(PanelIds.Workspaces));
        private readonly DockLayout exportVideo = new(CreateEditor(Fixed(436, PanelIds.Export), null, PanelIds.Timeline, FixedHeight), PanelIds.Timeline);
        private readonly DockLayout exportGraphic = new(CreateEditor(Fixed(436, PanelIds.Export), null, PanelIds.Layers, FixedHeight), PanelIds.Layers);
        private readonly DockLayout video = new(CreateEditor(null, Fixed(340, PanelIds.Clip), PanelIds.Timeline, FixedHeight), PanelIds.Timeline);
        private readonly DockLayout graphic = new(CreateEditor(null, Fixed(270, PanelIds.Easing), PanelIds.Layers, FixedHeight), PanelIds.Layers);

        private readonly DocumentViewModel document;
        private readonly Dictionary<Area, DockLayout> layouts = [];

        /// <summary>The file from which the layout is, null for the default one</summary>
        public string? FilePath { get; private set; }

        /// <summary>Why the file could not be read. The default layout is used instead</summary>
        public string? Error { get; private set; }

        /// <summary>Something is different from the file</summary>
        public bool IsChanged { get; private set; }

        /// <summary>Other layouts have to be shown</summary>
        public event Action? Loaded;

        /// <summary>The user moved a panel, changed a size or something else</summary>
        public event Action? Edited;

        public LayoutsViewModel(DocumentViewModel document)
        {
            this.document = document;
            Set(new Dictionary<Area, DockLayout>());
            document.Opened += Load;
            document.Changed += change =>
            {
                // Also after undo
                if (change.HasFlag(Change.Structure) && document.Project.Layout != FilePath) Load();
            };
        }

        private static DockGroup Fixed(double size, string panel) => new(panel) { Size = new(size) };

        private static DockSplit CreateEditor(DockNode? left, DockNode? right, string timeline, double height = 362)
        {
            DockNode?[] upper = [left, new DockGroup(PanelIds.Preview), right];
            return new DockSplit(true, new DockSplit(false, [.. upper.OfType<DockNode>()]), Fixed(height, timeline));
        }

        public static bool HasTabs(Area? area) => area is not null && defaults.ContainsKey(area.Value);

        /// <param name="isVideo">Whether the video is edited, and not a motion graphic</param>
        public DockLayout Get(Area? area, bool isVideo) => area switch
        {
            null => isVideo ? video : graphic,
            Area.Workspaces => workspaces,
            Area.Export => isVideo ? exportVideo : exportGraphic,
            _ => layouts[area.Value],
        };

        /// <summary>Everything that can be shown in an area, begins with its own panels</summary>
        /// <param name="names">Of the areas</param>
        public static IReadOnlyList<DockChoice> GetChoices(Area area, Func<Area, string> getName)
        {
            if (!HasTabs(area)) return [];
            var result = defaults[area]().Panels.Select(x => new DockChoice(x)).ToList();
            foreach (var (other, create) in defaults)
            {
                foreach (var panel in create().Panels.Where(x => PanelIds.IsAllowed(x, area) && result.All(y => y.Id != x))) result.Add(new DockChoice(panel, getName(other)));
            }
            return result;
        }

        #region Changes

        private void Set(IReadOnlyDictionary<Area, DockLayout> loaded)
        {
            foreach (var layout in layouts.Values) layout.Changed -= OnEdited;
            foreach (var (area, create) in defaults) layouts[area] = loaded.GetValueOrDefault(area) ?? create();
            foreach (var layout in layouts.Values) layout.Changed += OnEdited;
            IsChanged = false;
        }

        private void OnEdited()
        {
            IsChanged = true;
            Edited?.Invoke();
        }

        /// <summary>The default arrangement of one area. The project still uses the same file, which only changes with <see cref="Save"/>.</summary>
        public void Reset(Area area)
        {
            if (!HasTabs(area)) return;
            layouts[area].Changed -= OnEdited;
            layouts[area] = defaults[area]();
            layouts[area].Changed += OnEdited;
            IsChanged = true;
            Loaded?.Invoke();
        }

        /// <summary>The default arrangement of all areas, the project does not use a file anymore.</summary>
        public void ResetAll()
        {
            SetFile(null);
            Load();
        }

        #endregion

        #region Files

        /// <summary>The project uses this layout from now on.</summary>
        /// <exception cref="FormatException"/>
        /// <exception cref="IOException"/>
        /// <exception cref="UnauthorizedAccessException"/>
        public void Open(string path)
        {
            // The project stays as it is if the file is not valid
            Read(path);
            SetFile(path);
            Load();
        }

        /// <exception cref="IOException"/>
        /// <exception cref="UnauthorizedAccessException"/>
        public void Save(string path)
        {
            var areas = new JsonObject();
            foreach (var (area, layout) in layouts) areas[area.ToString()] = layout.Save();
            var json = new JsonObject { ["version"] = Version, ["areas"] = areas };
            File.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            (FilePath, Error, IsChanged) = (path, null, false);
            SetFile(path);
        }

        private void SetFile(string? path)
        {
            if (document.Project.Layout == path) return;
            // Before the change is announced, otherwise it would be loaded again
            FilePath = path;
            document.Project.Layout = path;
            document.Commit();
            document.Notify(Change.Structure);
        }

        private void Load()
        {
            (FilePath, Error) = (document.Project.Layout, null);
            var loaded = new Dictionary<Area, DockLayout>();
            if (FilePath is not null)
            {
                try
                {
                    loaded = Read(Find(FilePath));
                }
                catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    Error = e is FileNotFoundException or DirectoryNotFoundException ? "The file was not found" : e.Message;
                }
            }
            Set(loaded);
            Loaded?.Invoke();
        }

        /// <summary>The layout can have been copied together with the project.</summary>
        private string Find(string path)
        {
            if (File.Exists(path) || Path.GetDirectoryName(document.FilePath) is not { } folder) return path;
            var copy = Path.Combine(folder, Path.GetFileName(path));
            return File.Exists(copy) ? copy : path;
        }

        private static Dictionary<Area, DockLayout> Read(string path)
        {
            try
            {
                var json = JsonNode.Parse(File.ReadAllText(path));
                if ((int?)json?["version"] is not Version) throw new FormatException("The file is not a layout, or it is from a newer version");
                var result = new Dictionary<Area, DockLayout>();
                foreach (var area in defaults.Keys)
                {
                    if (DockLayout.Load(json["areas"]?[area.ToString()], x => PanelIds.IsAllowed(x, area) && allPanels.Contains(x)) is { } layout) result[area] = layout;
                }
                return result;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
            {
                throw new FormatException("The file is not a valid layout", e);
            }
        }

        private static readonly HashSet<string> allPanels = [.. defaults.Values.SelectMany(x => x().Panels)];

        #endregion
    }
}
