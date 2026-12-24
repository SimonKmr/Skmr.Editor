# MotionGraphics UI
This Projekt is in an early developement stage. Things are not done yet and up to change.

MotionGraphics UI is Graphical User Interface for Skmr.Editor . It allows users without programming experience to use the Motion Graphics Library from Skmr Editor and work more percise and preview the changes before rendering the image sequence. The purpose of the Program is to automate the generation of many different versions based on data that is provided. For Example if you want to make graphics based on the weather you should only need to setup a template and each day you can generate a new report based on that template.

![Screenshot](Images/Screenshot.png)

## Building
Open `Skmr.Editor.sln` in Visual Studio, select `Skmr.Editor.MotionGraphics.UI` as startup project and start it. `dotnet build` works as well.

## Areas
The menu at the left side switches between the areas of the editor. A click on the open area closes it, which leaves more space for the preview.

| Area | Content | Shortcut |
|---|---|---|
| Workspaces | The kind of video the project is made for. It is saved with the project and can be changed at any time, it decides which areas are available | `Ctrl` + `0` |
| Import | A script with its pictures, and the motion graphics that are made from it. Only in the workspace `Video essay` | `Ctrl` + `4` |
| Videos | The recordings of the project and what the analyzer found in them. Replaces preview and timeline while it is open | `Ctrl` + `1` |
| Motion Graphics | Size, frame rate and length of the composition, adding elements, and everything about the selected layer | `Ctrl` + `2` |
| Export | Saves the composition as a video, editing remains possible meanwhile | `Ctrl` + `3` |

A new area needs an entry in `Area` and in the list in `MainView`. Each part of the editor has its own view model, `MainViewModel` only connects them.

![Workspaces](Images/Workspaces.png)

## Import
![Import](Images/Import.png)

Scripts are written in Markdown, in any program. `Open folder…` shows a folder with scripts and pictures, for example a vault of Obsidian. The files in it are never changed. A script is divided into blocks:

| In the script | Becomes |
|---|---|
| `# Title` | `Title card` |
| `## Heading` | `Section card` |
| Text between empty lines | A passage, which will be recorded as a whole |
| `![[Picture.png]]` or `![](Picture.png)` | `Picture` |

What a kind of block becomes can be changed while nothing is selected, and for a single block after it was selected. Videos, sounds and missing files are listed as well.

`Edit text` is for small changes. They are saved in the project, not in the file.

### Templates
![Template](Images/Template.png)

A template is a composition in which `{text}` and `{picture}` are replaced by the block. `Edit template` opens it in the area Motion Graphics, with the content of the selected block. The changes apply to all blocks that use the template. `Edit only this one` makes a copy for the block, which is independent afterwards.

## Recordings
![Recordings](Images/Videos.png)

Drop videos or folders anywhere in the area `Videos`, or select them with `Add videos…`. They are saved in the project as paths, the files themselves are never changed or deleted.

`Analyze` measures the motion of a video, and searches for features such as health bars if a game is selected with `Search features of`. The videos are analyzed one after the other and the editor can be used meanwhile. The result is saved next to the video as `<video>.analysis.json`, `samples/AnalyzerSample` uses the same file.

The timeline shows every track of the analysis as a curve, with the name that it has in the [rules of the director](../Skmr.Editor.Director/RULES.md). The highest value of each curve reaches the upper end of its row, the number next to the name is the value at the playhead.

| Action | Input |
|---|---|
| Move the playhead | Click or drag in the ruler or the curves, arrow keys (`Shift` for whole seconds), `Home`, `End` |
| Remove the selected video from the project | `Delete` |

## Fonts
`Font` of a text lists all installed fonts. `FontFile` is only needed for fonts that are not installed, it replaces the other font settings. The font folder of Windows can not be used there, because the file dialog shows no files in it.

## Videos
The element `Video` shows H.264 from MP4, MOV and Matroska files, with 8 bits and 4:2:0 as almost all recordings use it. The files are read by the engine, FFmpeg is not needed.

`VideoStart` is the time in the video, in seconds, at which the layer begins. Trimming the beginning of the layer changes it, so that the picture stays at the same place in the timeline. The frame rates of video and composition can be different.

The sound of a video has to be AAC, only the first audio track is used. `Volume` is a percentage and can be animated, hidden layers are silent. The preview plays the sound with the default device of Windows and synchronizes the picture to it. The export mixes all layers to stereo AAC. A video whose sound is in another format can be exported after setting its `Volume` to 0.

The preview loads videos in the background and shows the previous picture until the new one is ready. The export waits for every frame.

## Timeline
`TimelineView` from [Skmr.Editor.UI.Components](../Skmr.Editor.UI.Components/README.md) contains ruler, playhead, zoom and scrolling and is shared by all areas. What it shows is an `ITimeline` with rows of the type `ITimelineRow`: `LayerRow` and `KeyframeRow` for the composition, `GraphRow` for the analysis. A new kind of row can be used in every timeline.

In the composition:

| Action | Input |
|---|---|
| Animate a property | Stopwatch next to its name. Afterwards every change of the value sets a keyframe at the playhead |
| Move keyframes | Drag, `Alt` + arrow keys for single frames |
| Snap to other keyframes, layers or the playhead | Hold `Shift` while dragging |
| Select several keyframes | Drag a rectangle, `Shift` or `Ctrl` + click, `Ctrl` + `A` |
| Easing | Right click on a keyframe, `F9` for easy ease |
| Copy, paste at the playhead, delete | `Ctrl` + `C`, `Ctrl` + `V`, `Delete` |
| Move or trim a layer | Drag its bar or the ends of the bar sideways |
| Change the order of the layers | Drag the name or the bar of a layer up or down, `Escape` to cancel |
| Move the playhead | Drag in the ruler, arrow keys, `Home`, `End` |
| Previous or next keyframe | `J`, `K` |
| Play | `Space` |
| Zoom, scroll sideways | `Alt` or `Ctrl` + mouse wheel, `Shift` + mouse wheel |
| Undo, redo | `Ctrl` + `Z`, `Ctrl` + `Y` |

Numbers can be changed by dragging them sideways (`Shift` for larger steps, on Windows the cursor is hidden and stays in place) or by clicking on them and typing. A click on a color opens its separate numbers.

The properties to the left of the preview are the same controls as in the timeline and can be used in the same way.
