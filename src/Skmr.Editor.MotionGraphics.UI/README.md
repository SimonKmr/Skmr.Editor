# MotionGraphics UI
This Projekt is in an early developement stage. Things are not done yet and up to change.

MotionGraphics UI is Graphical User Interface for Skmr.Editor . It allows users without programming experience to use the Motion Graphics Library from Skmr Editor and work more percise and preview the changes before rendering the image sequence. The purpose of the Program is to automate the generation of many different versions based on data that is provided. For Example if you want to make graphics based on the weather you should only need to setup a template and each day you can generate a new report based on that template.

![Screenshot](Images/Screenshot.png)

## Building
Open `Skmr.Editor.sln` in Visual Studio, select `Skmr.Editor.MotionGraphics.UI` as startup project and start it. The engine contains a C++ project, therefore `dotnet build` is not enough.

## Timeline
| Action | Input |
|---|---|
| Animate a property | Stopwatch next to its name. Afterwards every change of the value sets a keyframe at the playhead |
| Move keyframes | Drag, `Alt` + arrow keys for single frames |
| Snap to other keyframes, layers or the playhead | Hold `Shift` while dragging |
| Select several keyframes | Drag a rectangle, `Shift` or `Ctrl` + click, `Ctrl` + `A` |
| Easing | Right click on a keyframe, `F9` for easy ease |
| Copy, paste at the playhead, delete | `Ctrl` + `C`, `Ctrl` + `V`, `Delete` |
| Move or trim a layer | Drag its bar or the ends of the bar |
| Move the playhead | Drag in the ruler, arrow keys, `Home`, `End` |
| Previous or next keyframe | `J`, `K` |
| Play | `Space` |
| Zoom, scroll sideways | `Alt` or `Ctrl` + mouse wheel, `Shift` + mouse wheel |
| Undo, redo | `Ctrl` + `Z`, `Ctrl` + `Y` |

Numbers can be changed by dragging them sideways (`Shift` for larger steps, on Windows the cursor is hidden and stays in place) or by clicking on them and typing. A click on a color opens its separate numbers.

The properties to the left of the preview are the same controls as in the timeline and can be used in the same way.
