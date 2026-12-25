using Avalonia.Input;
using Avalonia.Media;
using System;
using System.Collections.Generic;

namespace Skmr.Editor.UI.Components.Explorer
{
    /// <summary>A kind of items, which has a button to show only them. Every kind needs a single object that is used everywhere.</summary>
    /// <param name="Icon">Geometry with a size of 20x20, for rows without a picture</param>
    public record ExplorerCategory(string Name, string Icon);

    /// <summary>A button, or an entry of a context menu</summary>
    public record ExplorerCommand(string Name, string? ToolTip, Action Run);

    /// <summary>What an <see cref="ExplorerView"/> shows</summary>
    public interface IExplorer
    {
        /// <summary>null if the name is already visible, for example in a tab</summary>
        string? Title { get; }

        /// <summary>In the order of their buttons</summary>
        IReadOnlyList<ExplorerCategory> Categories { get; }

        /// <summary>Empty ones are only visible if they want to. The same object has to be used as long as it means the same.</summary>
        IReadOnlyList<IExplorerSection> Sections { get; }

        /// <summary>Each has a button to show only the items with this tag</summary>
        IReadOnlyList<string> Tags => [];

        /// <summary><see cref="Tags"/> or the tags of items changed</summary>
        event Action? TagsChanged { add { } remove { } }

        /// <summary>Next to the title</summary>
        IReadOnlyList<ExplorerCommand> Commands => [];

        /// <summary>Explains how the first items get here, null as soon as there are some</summary>
        string? Hint { get; }

        /// <summary>null without problems</summary>
        string? Error => null;

        /// <summary>The user selected an item. It is not called again as long as it stays selected.</summary>
        void Select(IExplorerItem item);

        /// <summary>The user clicked on the item that is selected.</summary>
        void SelectAgain(IExplorerItem item) { }

        /// <summary>If several ones are selected, the first one is shown as selected.</summary>
        bool IsSelected(IExplorerItem item);

        /// <summary>The sections, their items, the hint or the error changed</summary>
        event Action? Changed;

        /// <summary>The details of items changed, for example because a picture was loaded</summary>
        event Action? DetailsChanged;

        /// <summary><see cref="IsSelected"/> has another result</summary>
        event Action? SelectionChanged;
    }

    /// <summary>Items below a heading</summary>
    public interface IExplorerSection
    {
        string Name { get; }
        string? ToolTip => null;

        /// <summary>Has to be another list if something in it changed. Folders come first.</summary>
        IReadOnlyList<IExplorerItem> Items { get; }

        /// <summary>To the right of the name</summary>
        ExplorerCommand? Command => null;

        /// <summary>The name is visible although there are no items</summary>
        bool IsVisibleWhenEmpty => false;
    }

    /// <summary>
    /// Something that can be selected, or a folder. Items are compared with <see cref="object.Equals(object)"/>,
    /// so that records can be created again whenever the content changes.
    /// </summary>
    public interface IExplorerItem
    {
        string Name { get; }

        /// <summary>null for folders</summary>
        ExplorerCategory? Category { get; }

        /// <summary>The search finds them like the name</summary>
        IReadOnlyList<string> Tags => [];

        /// <summary>The search also finds them, but they are not shown</summary>
        IReadOnlyList<string> Keywords => [];

        /// <summary>The content of a folder. Tiles do not show folders.</summary>
        IReadOnlyList<IExplorerItem> Items => [];

        /// <summary>Rows show the picture and the state instead of an icon. Tiles always have a picture.</summary>
        bool HasPicture => false;

        /// <summary>What is known at the moment, is asked again after <see cref="IExplorer.DetailsChanged"/></summary>
        ExplorerDetails GetDetails() => new();

        /// <summary>The context menu, it is asked once</summary>
        IReadOnlyList<ExplorerCommand> Commands => [];

        /// <summary>A row has a check box if it is not null. It is asked again after <see cref="IExplorer.DetailsChanged"/>.</summary>
        bool? IsChecked => null;

        /// <summary>The user clicked on the check box.</summary>
        void Check(bool isChecked) { }

        /// <summary>The user made a double click.</summary>
        void Open() { }

        /// <summary>The user drags the tile. Rows can not be dragged.</summary>
        /// <returns>null if it is not possible</returns>
        IExplorerDrag? BeginDrag() => null;
    }

    /// <param name="Length">In the corner of a tile</param>
    /// <param name="State">Below the name in a row</param>
    /// <param name="Progress">From 0 to 1, null if nothing is running</param>
    /// <param name="HasProblem">The item is marked, the tool tip or the state should contain the reason</param>
    /// <param name="Command">Button at the right side of a row</param>
    /// <param name="Mark">Color of a small square in front of the name of a tile</param>
    public record ExplorerDetails(IImage? Picture = null, string? Length = null, string? State = null, double? Progress = null, bool HasProblem = false, string? ToolTip = null, ExplorerCommand? Command = null, IBrush? Mark = null);

    /// <summary>An item that is being dragged out of the explorer</summary>
    public interface IExplorerDrag
    {
        void Move(PointerEventArgs e);
        void Drop(PointerEventArgs e);
        void Cancel();
    }
}
