# UI Components
Building blocks for user interfaces with [Avalonia](https://avaloniaui.net). They know nothing about projects, workspaces, videos or motion graphics, so that every program of Skmr.Editor can use them.

| Namespace | Content |
|---|---|
| `Skmr.Editor.UI.Components` | `Palette` with colors and small controls, `Dialogs` |
| `….Controls` | `NumberBox`, `ColorBox`, `PropertyRow`, `SkiaImage` for pictures drawn with Skia |
| `….Timeline` | `TimelineView` with ruler, playhead, zoom and scrolling. What it shows is an `ITimeline` with an `ITimelineRow` for each row |

Everything that belongs to a certain kind of content stays in the program, for example the rows for layers, keyframes and curves in `Skmr.Editor.MotionGraphics.UI`.
