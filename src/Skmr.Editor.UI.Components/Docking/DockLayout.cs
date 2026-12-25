using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace Skmr.Editor.UI.Components.Docking
{
    /// <summary>Where something is placed next to a group of panels</summary>
    public enum DockSide { Center, Left, Top, Right, Bottom }

    /// <summary>Either a fixed number of pixels, or a share of the space that remains</summary>
    public readonly record struct DockSize(double Value, bool IsShare = false)
    {
        public static DockSize Share(double value = 1) => new(value, true);

        public override string ToString() => Value.ToString("0.####", CultureInfo.InvariantCulture) + (IsShare ? "*" : "");

        public static bool TryParse(string? text, out DockSize result)
        {
            result = Share();
            if (string.IsNullOrEmpty(text)) return false;
            var isShare = text.EndsWith('*');
            if (!double.TryParse(isShare ? text[..^1] : text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return false;
            if (!(value > 0 && value < 100_000)) return false;
            result = new(value, isShare);
            return true;
        }
    }

    /// <summary>A part of a layout, either <see cref="DockSplit"/> or <see cref="DockGroup"/></summary>
    public abstract class DockNode
    {
        /// <summary>Along the direction of the split that contains it</summary>
        public DockSize Size { get; set; } = DockSize.Share();
    }

    /// <summary>Several parts next to each other, or below each other</summary>
    public sealed class DockSplit(bool isVertical, params DockNode[] children) : DockNode
    {
        /// <summary>The first one is at the top, otherwise at the left side</summary>
        public bool IsVertical { get; } = isVertical;
        public List<DockNode> Children { get; } = [.. children];
    }

    /// <summary>Panels at the same place, only the selected one is visible</summary>
    public sealed class DockGroup(params string[] panels) : DockNode
    {
        public List<string> Panels { get; } = [.. panels];
        public string Selected { get; set; } = panels.FirstOrDefault() ?? "";
    }

    /// <summary>
    /// The arrangement of panels, which are only known by their names here. Every panel is in it once at most, and there is always at least one.
    /// </summary>
    public sealed class DockLayout
    {
        private const int MaximumDepth = 32;
        private const double MinimumShare = 0.02, MinimumPixels = 40;

        public DockNode Root { get; private set; }

        /// <summary>The panel that gets the keys which the clicked one does not use, null for none</summary>
        public string? KeyPriority { get; private set; }

        /// <summary>The size of something changed, or everything else</summary>
        public event Action? Changed;

        public DockLayout(DockNode root, string? keyPriority = null)
        {
            Root = root;
            KeyPriority = keyPriority;
        }

        /// <summary>From the top left to the bottom right</summary>
        public IEnumerable<DockGroup> Groups => GetGroups(Root);
        public IEnumerable<string> Panels => Groups.SelectMany(x => x.Panels);
        public IEnumerable<string> VisiblePanels => Groups.Select(x => x.Selected);

        public DockGroup? Find(string panel) => Groups.FirstOrDefault(x => x.Panels.Contains(panel));

        private static IEnumerable<DockGroup> GetGroups(DockNode node) => node is DockSplit split ? split.Children.SelectMany(GetGroups) : [(DockGroup)node];

        public void Select(string panel)
        {
            if (Find(panel) is not { } group || group.Selected == panel) return;
            group.Selected = panel;
            Changed?.Invoke();
        }

        public void SetKeyPriority(string? panel)
        {
            if (KeyPriority == panel) return;
            KeyPriority = panel;
            Changed?.Invoke();
        }

        /// <summary>After the user dragged a border</summary>
        public void SetSizes(DockSplit split, IReadOnlyList<DockSize> sizes)
        {
            if (sizes.Count != split.Children.Count || split.Children.Select(x => x.Size).SequenceEqual(sizes)) return;
            for (int i = 0; i < sizes.Count; i++) split.Children[i].Size = sizes[i];
            Changed?.Invoke();
        }

        /// <summary>The last panel can not be closed, there would be no place left to add another one.</summary>
        public bool CanClose(string panel) => Find(panel) is not null && Panels.Skip(1).Any();

        public void Close(string panel)
        {
            if (!CanClose(panel)) return;
            Remove(panel);
            Root = Simplify(Root)!;
            Changed?.Invoke();
        }

        /// <summary>Moves a panel to a group or next to it, or adds it if it was not visible until now.</summary>
        /// <param name="index">Place in the group, only for <see cref="DockSide.Center"/>. null for the end</param>
        public void Move(string panel, DockGroup target, DockSide side = DockSide.Center, int? index = null)
        {
            if (!Groups.Contains(target)) return;
            var source = Find(panel);
            if (source == target)
            {
                // It would be next to an empty group
                if (side != DockSide.Center && target.Panels.Count == 1) return;
                var old = target.Panels.IndexOf(panel);
                // The place behind it moves when it is removed
                if (index > old) index--;
                if (side == DockSide.Center && (index ?? target.Panels.Count - 1) == old)
                {
                    Select(panel);
                    return;
                }
            }

            Remove(panel);
            if (side == DockSide.Center)
            {
                target.Panels.Insert(Math.Clamp(index ?? target.Panels.Count, 0, target.Panels.Count), panel);
                target.Selected = panel;
            }
            else Insert(new DockGroup(panel), target, side);
            Root = Simplify(Root)!;
            Changed?.Invoke();
        }

        private void Remove(string panel)
        {
            if (Find(panel) is not { } group) return;
            var index = group.Panels.IndexOf(panel);
            group.Panels.RemoveAt(index);
            if (group.Selected == panel) group.Selected = group.Panels.Count == 0 ? "" : group.Panels[Math.Min(index, group.Panels.Count - 1)];
        }

        private void Insert(DockGroup group, DockGroup target, DockSide side)
        {
            var isVertical = side is DockSide.Top or DockSide.Bottom;
            var isBehind = side is DockSide.Right or DockSide.Bottom;
            var parent = FindParent(Root, target);

            // Both get one half
            if (parent?.IsVertical == isVertical)
            {
                target.Size = group.Size = target.Size with { Value = target.Size.Value / 2 };
                parent.Children.Insert(parent.Children.IndexOf(target) + (isBehind ? 1 : 0), group);
                return;
            }
            var split = new DockSplit(isVertical) { Size = target.Size };
            if (parent is null) Root = split;
            else parent.Children[parent.Children.IndexOf(target)] = split;
            target.Size = group.Size = DockSize.Share();
            split.Children.AddRange(isBehind ? [target, group] : [group, target]);
        }

        private static DockSplit? FindParent(DockNode node, DockNode child)
        {
            if (node is not DockSplit split) return null;
            return split.Children.Contains(child) ? split : split.Children.Select(x => FindParent(x, child)).FirstOrDefault(x => x is not null);
        }

        /// <summary>Removes groups without panels, and splits that do not separate anything anymore.</summary>
        private static DockNode? Simplify(DockNode node)
        {
            if (node is DockGroup group) return group.Panels.Count > 0 ? group : null;

            var split = (DockSplit)node;
            var children = new List<DockNode>();
            foreach (var child in split.Children.Select(Simplify).OfType<DockNode>())
            {
                if (child is DockSplit inner && inner.IsVertical == split.IsVertical) children.AddRange(Resize(inner));
                else children.Add(child);
            }
            if (children.Count == 0) return null;
            if (children.Count == 1)
            {
                children[0].Size = split.Size;
                return children[0];
            }
            // Something has to use the space of what was removed
            if (!children.Any(x => x.Size.IsShare))
            {
                var largest = children.MaxBy(x => x.Size.Value)!;
                largest.Size = DockSize.Share();
            }
            // Halving them again and again would end with nothing
            var unit = children.Where(x => x.Size.IsShare).Max(x => x.Size.Value);
            foreach (var child in children) child.Size = child.Size.IsShare ? DockSize.Share(Math.Max(child.Size.Value / unit, MinimumShare)) : new(Math.Max(child.Size.Value, MinimumPixels));
            split.Children.Clear();
            split.Children.AddRange(children);
            return split;
        }

        // The parts of a split with the same direction, so that they need as much space as it had
        private static IEnumerable<DockNode> Resize(DockSplit split)
        {
            var shares = split.Children.Where(x => x.Size.IsShare).Sum(x => x.Size.Value);
            foreach (var child in split.Children)
            {
                if (child.Size.IsShare) child.Size = split.Size with { Value = split.Size.Value * child.Size.Value / shares };
                yield return child;
            }
        }

        #region File

        public JsonObject Save()
        {
            var json = new JsonObject { ["root"] = Save(Root) };
            if (KeyPriority is not null) json["keyPriority"] = KeyPriority;
            return json;
        }

        private static JsonObject Save(DockNode node)
        {
            var json = new JsonObject { ["size"] = node.Size.ToString() };
            if (node is DockSplit split)
            {
                json[split.IsVertical ? "rows" : "columns"] = new JsonArray([.. split.Children.Select(Save)]);
                return json;
            }
            var group = (DockGroup)node;
            json["panels"] = new JsonArray([.. group.Panels.Select(x => (JsonNode)x)]);
            if (group.Selected != group.Panels[0]) json["selected"] = group.Selected;
            return json;
        }

        /// <param name="isAllowed">Panels that do not exist, for example because the file is from another version, are left out</param>
        /// <returns>null if nothing remains</returns>
        /// <exception cref="FormatException"/>
        public static DockLayout? Load(JsonNode? json, Func<string, bool> isAllowed)
        {
            try
            {
                var used = new HashSet<string>();
                if (json?["root"] is not JsonObject root || Simplify(Load(root, x => isAllowed(x) && used.Add(x), 0)) is not { } node) return null;
                var priority = (string?)json["keyPriority"];
                return new DockLayout(node, priority is not null && isAllowed(priority) ? priority : null);
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                throw new FormatException("The layout is invalid", e);
            }
        }

        private static DockNode Load(JsonObject json, Func<string, bool> isUsable, int depth)
        {
            if (depth > MaximumDepth) throw new FormatException("The layout is invalid");
            DockSize.TryParse((string?)json["size"], out var size);

            var rows = json["rows"] as JsonArray;
            if ((rows ?? json["columns"] as JsonArray) is { } children)
            {
                return new DockSplit(rows is not null, [.. children.OfType<JsonObject>().Select(x => Load(x, isUsable, depth + 1))]) { Size = size };
            }
            var panels = (json["panels"] as JsonArray ?? []).Select(x => (string?)x).OfType<string>().Where(isUsable).ToArray();
            var group = new DockGroup(panels) { Size = size };
            if ((string?)json["selected"] is { } selected && panels.Contains(selected)) group.Selected = selected;
            return group;
        }

        public DockLayout Clone() => new(Clone(Root), KeyPriority);

        private static DockNode Clone(DockNode node) => node switch
        {
            DockSplit split => new DockSplit(split.IsVertical, [.. split.Children.Select(Clone)]) { Size = split.Size },
            DockGroup group => new DockGroup([.. group.Panels]) { Size = group.Size, Selected = group.Selected },
            _ => throw new NotSupportedException(),
        };

        #endregion
    }
}
