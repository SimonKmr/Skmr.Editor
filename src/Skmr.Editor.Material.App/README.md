# Skmr.Editor.Material.App
A program for recordings: it lists everything in your folders, measures the videos, and you can write down what is in them. It has no projects and does not edit videos, that is what [Skmr.Editor.App](../Skmr.Editor.App/README.md) is for. Both programs read the same files, everything that was measured or written down here is available there as well.

![Library](Images/Library.png)

## Building
Open `Skmr.Editor.sln` in Visual Studio, select `Skmr.Editor.Material.App` as startup project and start it. `dotnet build` works as well.

## Areas
| Area | Content | Shortcut |
|---|---|---|
| Workspaces | All areas with a short description | `Ctrl` + `0` |
| Library | The files of all folders, with filters. Next to them the selected file with its notes and metadata | `Ctrl` + `1` |
| Review | A large picture with the timeline, to write down tags, markers and segments | `Ctrl` + `2` |
| Analysis | Measures the videos of whole folders | `Ctrl` + `3` |
| Analyzers | What is measured, which analyzers a folder uses, and what they find in a picture | `Ctrl` + `4` |

The panels can be moved like in the editor, see [Panels](../Skmr.Editor.App/README.md#panels). Their places are remembered when the program is closed, `View` → `Reset this workspace` brings the original ones back.

## Library
| Action | Input |
|---|---|
| Add a folder | `Add folder…`, `Ctrl` + `O`, or drop it on the window. The folders in it are included |
| Remove a folder | Right click on it. Only the entry is removed, never the files |
| Select a file | Click, arrow keys, `Page up`, `Page down`, `Home`, `End` |
| Open it in Review | Double click or `Enter` |
| Analyze it | Right click |
| Read the folders again | `F5` |

The search finds names, tags and notes. A file has to match all chosen tags. The strip below a picture shows how loud the video is and its segments, or the progress of its analysis. `Newest first` uses the date of the file, which is normally the end of the recording.

## Review
The keys are the same as for the files in the editor: arrow keys for the playhead, `Q` for a marker, `W` for the beginning and again for the end of a segment, `Space` to play a video or a sound. Playing stops when neither the picture nor the timeline is visible anymore.

## Analysis
![Analysis](Images/Analysis.png)

`Analyze` measures all videos of the chosen folder that have no analysis yet, one after the other. You can continue to work meanwhile. Right click on a video to analyze it again, for example with other analyzers.

## Analyzers
![Analyzers](Images/Analyzers.png)

The switches belong to the chosen folder and the folders in it, as long as those have no own choice. They are used by the next analysis, existing ones do not change. `Try it` shows what the selected analyzer finds at the playhead, without analyzing the whole video.

The analyzers for League of Legends and Valorant are not finished and can not be used yet.

## What is saved
Tags, markers, segments, the analysis and the chosen analyzers are saved [next to the files](../Skmr.Editor.Material/README.md#saved-next-to-the-files). The list of the folders and the places of the panels are in `%AppData%/Skmr.Editor/material.json`.
