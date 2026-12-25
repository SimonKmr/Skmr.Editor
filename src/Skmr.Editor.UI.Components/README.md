# UI Components
Building blocks for user interfaces with [Avalonia](https://avaloniaui.net). They know nothing about projects, workspaces, videos or motion graphics, so that every program of Skmr.Editor can use them.

| Namespace | Content |
|---|---|
| `Skmr.Editor.UI.Components` | `Palette` with colors and small controls, `Dialogs` |
| `….Controls` | `NumberBox`, `ColorBox`, `CurveBox` for Bezier curves, `PropertyRow`, `SkiaImage` for pictures drawn with Skia |
| `….Timeline` | `TimelineView` with ruler, playhead, zoom and scrolling. What it shows is an `ITimeline` with an `ITimelineRow` for each row |
| `….Text` | `TextEditor` for text and code, `TextDocument` with the text and its undo steps |
| `….Text.Markdown` | `MarkdownLanguage` for the editor, `MarkdownParser`, `MarkdownView` for the formatted text |

A new language for the editor implements `ITextLanguage`. It gets the text line by line and returns what each part means, `TextTheme` decides how that looks:

```csharp
var editor = new TextEditor(new MarkdownLanguage(), TextTheme.Prose);
editor.Document.Text = "# Title";
window.Content = editor.View;
```

`MarkdownParser` reads headings, paragraphs, lists, tasks, quotes, code and dividers. Tables and pictures remain normal text, and links can not be clicked yet.

Everything that belongs to a certain kind of content stays in the program, for example the rows for layers, keyframes and curves in `Skmr.Editor.MotionGraphics.UI`.
