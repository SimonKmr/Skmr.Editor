using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Skmr.Editor.UI.Components.Docking
{
    /// <summary>The layouts of all areas of a program. The user can change them, and return to the default ones.</summary>
    /// <param name="defaults">How each area looks at first. Areas without one have no panels that can be moved</param>
    /// <param name="isAllowed">Whether a panel can be used in an area, null if all of them can be used everywhere</param>
    public sealed class LayoutSet<T> where T : struct, Enum
    {
        private readonly IReadOnlyDictionary<T, Func<DockLayout>> defaults;
        private readonly Func<string, T, bool>? isAllowed;
        private readonly HashSet<string> allPanels;
        private readonly Dictionary<T, DockLayout> layouts = [];

        /// <summary>The user moved a panel, changed a size or something else</summary>
        public event Action? Edited;

        public LayoutSet(IReadOnlyDictionary<T, Func<DockLayout>> defaults, Func<string, T, bool>? isAllowed = null)
        {
            (this.defaults, this.isAllowed) = (defaults, isAllowed);
            allPanels = [.. defaults.Values.SelectMany(x => x().Panels)];
            Set(new Dictionary<T, DockLayout>());
        }

        public bool Contains(T area) => defaults.ContainsKey(area);

        public DockLayout Get(T area) => layouts[area];

        /// <summary>Everything that can be shown in an area, begins with its own panels</summary>
        /// <param name="getName">Of the areas</param>
        public IReadOnlyList<DockChoice> GetChoices(T area, Func<T, string> getName)
        {
            if (!Contains(area)) return [];
            var result = defaults[area]().Panels.Select(x => new DockChoice(x)).ToList();
            foreach (var (other, create) in defaults)
            {
                foreach (var panel in create().Panels.Where(x => IsAllowed(x, area) && result.All(y => y.Id != x))) result.Add(new DockChoice(panel, getName(other)));
            }
            return result;
        }

        private bool IsAllowed(string panel, T area) => isAllowed?.Invoke(panel, area) != false;

        /// <summary>Replaces all layouts.</summary>
        /// <param name="loaded">The other areas get their default one</param>
        public void Set(IReadOnlyDictionary<T, DockLayout> loaded)
        {
            foreach (var (area, create) in defaults) Set(area, loaded.GetValueOrDefault(area) ?? create());
        }

        /// <summary>The default arrangement of one area</summary>
        public void Reset(T area) => Set(area, defaults[area]());

        private void Set(T area, DockLayout layout)
        {
            if (layouts.TryGetValue(area, out var old)) old.Changed -= OnEdited;
            layouts[area] = layout;
            layout.Changed += OnEdited;
        }

        private void OnEdited() => Edited?.Invoke();

        public JsonObject Save()
        {
            var areas = new JsonObject();
            foreach (var (area, layout) in layouts) areas[area.ToString()] = layout.Save();
            return areas;
        }

        /// <returns>For <see cref="Set(IReadOnlyDictionary{T, DockLayout})"/>. Panels that do not exist in this version are left out</returns>
        /// <exception cref="FormatException"/>
        /// <exception cref="InvalidOperationException">It is something else</exception>
        public IReadOnlyDictionary<T, DockLayout> Load(JsonNode? json)
        {
            var result = new Dictionary<T, DockLayout>();
            foreach (var area in defaults.Keys)
            {
                if (DockLayout.Load(json?[area.ToString()], x => IsAllowed(x, area) && allPanels.Contains(x)) is { } layout) result[area] = layout;
            }
            return result;
        }
    }
}
