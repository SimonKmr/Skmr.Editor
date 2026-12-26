# Material
Looking through recordings and describing them: a list of files, pages that show videos, sounds and pictures, their analysis, metadata, tags, markers and segments. It knows nothing about projects or motion graphics, so that several programs can use it. `Skmr.Editor.App` and `Skmr.Editor.Material.App` do so.

| Namespace | Content |
|---|---|
| `Skmr.Editor.Material.Files` | Kinds of files, folders, metadata, and the two interfaces for the program |
| `….ViewModels` | `FilesViewModel` for the list and the opened file, `VideosViewModel` with the analysis, `ProfilesViewModel`, `NotesViewModel`, `SoundsViewModel`, `FileDetailsViewModel` |
| `….Views.Files` | `FilePanels` with the list and the pages, `NotesPanel`, `MetadataPanel` |
| `….Views.Timeline` | Rows for the sound, the analysis and the notes |
| `….Videos`, `….Sound` | Reading pictures in the background, thumbnails, playing sound on Windows, Linux and macOS |

## Use it in a program
The program only supplies two things:

| Interface | Answers | In `Skmr.Editor.App` | In `Skmr.Editor.Material.App` |
|---|---|---|---|
| `IFileCollection` | Which files belong together, and where this is saved | `ProjectFiles`, the files of the project | `LibraryViewModel`, the files of all folders |
| `IEditHistory` | In which order the steps of the program and the ones of the notes are undone | `DocumentViewModel` | Only the notes can be undone |

```csharp
var files = new FilesViewModel(collection);
var profiles = new ProfilesViewModel(files);
var videos = new VideosViewModel(files, profiles);
var notes = new NotesViewModel(history, files);

var panels = new FilePanels(files, videos, notes, [new VideoPage(files, videos, profiles, notes)], () => true);
// panels.List, panels.Page and a new NotesPanel(notes, …) can be placed anywhere
```

A program with thousands of files creates `new VideosViewModel(files, profiles, isLibrary: true)`. Then only the videos that are opened or analyzed are loaded. `ProfilesViewModel` can also be created without the files, and gets the folder with `Open`. For programs with their own pages, `PictureView` shows only the opened picture, and `VideoPlayer` can be shown and controlled with the [player](../Skmr.Editor.UI.Components/README.md) of the UI components.

The metadata have two places. Pages that get a `FileDetailsViewModel` have the button `Details` and show them next to the picture. A program with an own panel for them creates a `MetadataPanel` instead, and calls `SetVisible` when it is shown or hidden, because reading them takes a moment.

## Saved next to the files
The files themselves are never changed.

| File | Content |
|---|---|
| `<file>.analysis.json` | What the analyzer found |
| `<file>.notes.json` | Tags, markers and segments |
| `analysis.profile.json` | Which analyzers are used in this folder and the folders in it |
| `sound.names.json` | Names of the sounds of all videos in this folder and the folders in it, for example `{ "names": { "2": "Microphone" } }` |

```json
{
  "name": "Gaming, Lost Ark",
  "analyzers": [ "motion", "loudness", "lostark.healthbars" ]
}
```

A profile can also be written by hand with another name and other analyzers. It is listed as soon as a video of the folder is opened, and can be chosen for other folders until the program is closed. Choosing another profile for the same folder replaces the file, keep a copy of it if you still need it.

| Analyzer | Finds |
|---|---|
| `motion` | How much the picture changes |
| `loudness` | How loud the sound is |
| `lostark.healthbars` | Health bars of the enemies in Lost Ark |

Unknown ones are ignored. More of them are planned, the complete list is `Analyzers` in `Skmr.Editor.Analyzer`.

## Remembered on this computer
These files only save time and can be deleted at any time. They are created again when a file changed, and the ones that were not used for the longest time are deleted.

| Folder in `%LocalAppData%/Skmr.Editor` | Content | Size |
|---|---|---|
| `Waveforms` | The waveforms of sounds | About 1.4 MB for an hour of each sound, up to 500 MB |
| `Previews` | Small pictures of videos and pictures, and their format | About 10 to 130 kB for each file, up to 500 MB |
