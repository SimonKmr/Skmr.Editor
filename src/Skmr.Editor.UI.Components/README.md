# UI Components
Building blocks for user interfaces with [Avalonia](https://avaloniaui.net). They know nothing about projects, workspaces, videos or motion graphics, so that every program of Skmr.Editor can use them.

| Namespace | Content |
|---|---|
| `Skmr.Editor.UI.Components` | `EditorTheme` for the controls of Avalonia, `Palette` with colors and small controls, `Dialogs` |
| `….Controls` | `NumberBox`, `ColorBox`, `CurveBox` for Bezier curves, `PropertyRow`, `NameBox` to rename something where it is shown, `SkiaImage` for pictures drawn with Skia |
| `….Player` | `PlayerPanel` with a picture that moves (`PlayerView`) and the buttons below it (`PlayerControls`). What they show and control is an `IPlayerPicture` and an `IPlayback` |
| `….Timeline` | `TimelineView` with ruler, playhead, zoom and scrolling. What it shows is an `ITimeline` with an `ITimelineRow` for each row. `ZoomLevels` keeps long rows of values fast |
| `….Explorer` | `ExplorerView` with a search and buttons for the kinds of content, as tiles or as rows with folders. What it shows is an `IExplorer` with an `IExplorerItem` for each entry |
| `….Docking` | `DockView` with panels that can be moved with tabs. A `DockItem` is a panel, the `DockLayout` describes where they are and can be saved as JSON. A `LayoutSet` keeps one for every area of a program, with the default ones |
| `….Text` | `TextEditor` for text and code, `TextDocument` with the text and its undo steps |
| `….Text.Markdown` | `MarkdownLanguage` for the editor, `MarkdownParser`, `MarkdownView` for the formatted text |

A program calls `EditorTheme.Apply(application)` when it starts, so that all controls have the same colors. The [style guide](STYLEGUIDE.md) shows them and describes when to use which one.

An explorer only describes its content. Searching, folders, selection, keys, context menus and dragging belong to the view. `ClipExplorer` in `Skmr.Editor.App` and `FileExplorer` in `Skmr.Editor.Material` are examples:

```csharp
var category = new ExplorerCategory("Videos", "M2,3 H18 V17 H2 Z");     // one object for each kind, everywhere

record VideoItem(string Name, IImage Picture) : IExplorerItem
{
    public ExplorerCategory? Category => category;                       // null for a folder
    public bool HasPicture => true;
    public ExplorerDetails GetDetails() => new(Picture, Length: "0:12", State: "Analyzed");
}

panel.Content = new ExplorerView(explorer, ExplorerLayout.Rows);         // or Tiles
```

The two parts of a `PlayerPanel` can also be placed independently. The picture knows how it is drawn, the playback which buttons do what. `VideoPlayer` in `Skmr.Editor.Material` is both for a video file, `CompositionPicture` and `CompositionPlayback` in `Skmr.Editor.App` are for a composition:

```csharp
var player = new VideoPlayer(videos);
panel.Content = new PlayerPanel(player, player);
```

Time and sound are not part of it, `PlaybackClock` and `SoundPlayer` in `Skmr.Editor.Material` do that. The program decides what the keys do.

A new language for the editor implements `ITextLanguage`. It gets the text line by line and returns what each part means, `TextTheme` decides how that looks:

```csharp
var editor = new TextEditor(new MarkdownLanguage(), TextTheme.Prose);
editor.Document.Text = "# Title";
window.Content = editor.View;
```

For code, `HasLineNumbers` and `HighlightsCaretLine` can be switched on. `Marks` underlines errors and shows their messages below the mouse, `Notes` draws something at the right side of a line, and `Complete` returns what can be written at the caret (`Ctrl` + `Space`, `Enter` or `Tab` takes it, `Esc` closes the list). `Document.Update` takes over a text that was changed somewhere else, for example by a slider. The rules in `Skmr.Editor.App` use all of it.

`MarkdownParser` reads headings, paragraphs, lists, tasks, quotes, code and dividers. Tables and pictures remain normal text, and links can not be clicked yet.

Everything that belongs to a certain kind of content stays in the program, for example the rows for layers, keyframes and curves in `Skmr.Editor.App`.
