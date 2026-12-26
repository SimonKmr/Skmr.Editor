using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.UI.Components.Docking
{
    /// <summary>A panel that can be placed anywhere in a <see cref="DockView"/>. It is created once, and moves to the place where it is needed.</summary>
    /// <param name="Id">Used in files, must not change</param>
    public sealed record DockItem(string Id, string Name, Control Content)
    {
        /// <summary>For <see cref="GetCommand"/>: nobody else gets the key, the focused control inside of the panel uses it.</summary>
        public static Action LeaveToFocus { get; } = () => { };

        /// <summary>What a key does in this panel, null if it does nothing. The property itself is null if the panel has no keys at all.</summary>
        public Func<KeyEventArgs, Action?>? GetCommand { get; init; }

        /// <summary>Keys that do something only once until they are released, for example because they add something</summary>
        public IReadOnlyList<Key> SingleKeys { get; init; } = [];

        /// <summary>Borders can not be dragged further than this</summary>
        public Size MinimumSize { get; init; } = new(140, 100);
    }

    /// <summary>A panel that can be added to the current layout</summary>
    /// <param name="Origin">Where it is used normally, null if it is here</param>
    public sealed record DockChoice(string Id, string? Origin = null);
}
