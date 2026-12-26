# Skmr.Editor.App
This Projekt is in an early developement stage. Things are not done yet and up to change.

Skmr.Editor.App is Graphical User Interface for Skmr.Editor . It allows users without programming experience to use the Motion Graphics Library from Skmr Editor and work more percise and preview the changes before rendering the image sequence. The purpose of the Program is to automate the generation of many different versions based on data that is provided. For Example if you want to make graphics based on the weather you should only need to setup a template and each day you can generate a new report based on that template.

![Screenshot](Images/Screenshot.png)

## Building
Open `Skmr.Editor.sln` in Visual Studio, select `Skmr.Editor.App` as startup project and start it. `dotnet build` works as well.

## Areas
The menu at the left side switches between the areas of the editor. A click on the open area closes it, which leaves more space for the preview. The panels of most areas can be [arranged](#panels) freely.

| Area | Content | Shortcut |
|---|---|---|
| Workspaces | The kind of video the project is made for. It is saved with the project and can be changed at any time, in `Video essay` every project has a script | `Ctrl` + `0` |
| Files | Everything the video is made of: videos, sounds, pictures and scripts. Replaces preview and timeline while it is open | `Ctrl` + `1` |
| Motion Graphics | Which composition is edited, its size, frame rate and length, adding elements, and everything about the selected layer | `Ctrl` + `2` |
| Soundbooth | Records the script, passage by passage | `Ctrl` + `3` |
| Director | Plans what is shown during every passage of the script, and creates the video from that | `Ctrl` + `4` |
| Nonlinear Editor | Puts videos, sounds, pictures and motion graphics together to the video | `Ctrl` + `5` |
| Export | Saves the video of the Nonlinear Editor as a file with AV1, editing remains possible meanwhile | `Ctrl` + `6` |

A new area needs an entry in `Area`, in the list in `MainView`, and its panels in `LayoutsViewModel`. Each part of the editor has its own view model, `MainViewModel` only connects them.

![Workspaces](Images/Workspaces.png)

## Panels
Every panel has a tab. Several panels in the same place share it, and only one of them is visible. The areas Workspaces and Export always look the same and have no tabs.

| Action | Input |
|---|---|
| Move a panel | Drag its tab. At an edge of another panel it is placed next to it, in the middle it becomes another tab. `Esc` cancels |
| Add a panel, also from another area | `+` next to the tabs |
| Close a panel | `×` or the middle mouse button on its tab, `+` brings it back |
| Change the size | Drag the border between two panels |

A panel exists at most once in every area. The panels for motion graphics are only available in the area Motion Graphics, because the other ones always mean the video.

### Keys
Several panels know the same keys, for example `Space`. The first of these that can use a key gets it:

1. The text field in which you write
2. The panel that was clicked last, it has a filled blue circle in its tab. `Esc` or a click on an empty place removes it
3. The panel with the empty blue circle in its tab, or the same one if it was clicked. A right click on another tab and `Has key priority` changes it, there is one in every area

Only one video or sound plays at a time, and it stops when its panel is not visible anymore.

### Layouts
The menu `View` saves the panels of all areas as a file (`.sklayout`), which can be loaded in every project. The project only contains the path of the file. Changes are written to it with `Save layout`, otherwise they are lost when the program ends. Without a file, or if it is missing, the default layout is used. `Reset` returns to it, for one or for all areas.

## Files
![Files](Images/Files.png)

There is a single list for all files. What is shown next to it depends on the kind of the opened file:

| Kind | Page |
|---|---|
| Script (`.md`, `.txt`) | Its blocks, and the motion graphics that are made from them |
| Video (`.mp4`, `.mkv`, `.webm`, `.mov`, `.m4v`) | A picture at the playhead, its sound as a waveform, and the tracks of the analyzer |
| Sound (`.wav`, `.m4a`) | Its waveform, can be played |
| Picture | The picture |

The upper part of the list contains the files of the project. Drop files or folders anywhere in the area, or select them with `Add files…`. The project only saves their paths, the files themselves are never changed or deleted.

`Open folder…` shows a folder below them, with everything in it. Its files can be opened without adding them to the project, a right click adds them. Files with a format that can not be read, for example MP3, are listed as well and their page shows the reason.

`Search` and the buttons below it show only the files with this name or kind, in the project and in all folders. The explorer of the Nonlinear Editor has the same ones. Folders with many files list the first 200, the search finds the others.

`Details` shows the metadata of the opened file, and stays switched on for all others: size and date, when, where and with which device it was recorded, and the codec, resolution, frame rate, bit rate and colors of a video, or the exposure of a photo. Values that the file does not contain are left out. A right click copies a value. For videos they are next to the picture, the timeline below keeps the complete width.

A new kind of file needs a page that implements `IFilePage` and has to be passed to `FilePanels` in `MainView`. The list, the pages for videos, sounds and pictures, and the notes are in [Skmr.Editor.Material](../Skmr.Editor.Material/README.md), because they work without a project.

### Tags, markers and segments
![Tags, markers and segments](Images/Notes.png)

You can write down what is in a file, and use it later in all other areas:

- **Tags** describe the whole file. Add them in the panel `Notes`, several ones are separated by commas. The buttons above the list show only the files with a tag.
- **Markers** are single moments in a video or sound, **segments** are parts of it. Each has a name, a color and a longer note. Several ones can have the same name, they mean the same then.

| Action | Input |
|---|---|
| Add a marker at the playhead | `+ Marker` in `Notes` or `Q` |
| Add a segment of 5 seconds at the playhead | `+ Segment` in `Notes` |
| Begin a segment at the playhead, and end it | `W`, and `W` again. At the same place it is discarded |
| Move or trim | Drag a marker, a segment or its ends. They snap to each other and to the playhead, not with `Shift` |
| Edit the name, color and note | Click on it in `Notes`, or double click in the timeline. `Enter` closes it again |
| Delete | `Delete` or `X` while it is selected |

They are saved next to the file as `<file>.notes.json`, the file itself is never changed. Every project that uses the file knows them, and the notes have to be moved together with it. `Undo` also works for them.

| Area | Use |
|---|---|
| Nonlinear Editor | Segments are listed behind their file and can be dragged to a track like a file of their own. Markers are visible on the clips. Clips, their ends and fades snap to them, the playhead does with `Shift` |
| Director | A segment can be chosen for a passage. It is shown until it ends or the passage is over |
| Rules | `Tag::dog`, `Marker::bark` and `Segment::shaky` are 1 where they apply and 0 everywhere else, see the [rules of the director](../Skmr.Editor.Director/RULES.md#notes) |

The search finds tags, markers and segments as well, everywhere.

| Action | Input |
|---|---|
| Move the playhead of a video or a sound | Click or drag in the ruler or below it, arrow keys (`Shift` for whole seconds), `Home`, `End` |
| Play a video or a sound | `Space` |
| Remove the opened file from the project | `Delete`, for videos and sounds only in the list |

### Scripts
![Script](Images/Script.png)

Scripts are written in Markdown, in any program. Open the folder in which you write them, for example a vault of Obsidian, and click on a script. `Use this script` makes it the script of the project, it is always the first one in the list then. It is divided into blocks:

| In the script | Becomes |
|---|---|
| `# Title` | `Title card` |
| `## Heading` | `Section card` |
| Text between empty lines | A passage, which will be recorded as a whole |
| `![[Picture.png]]` or `![](Picture.png)` | `Picture` |

What a kind of block becomes can be changed while nothing is selected, and for a single block after it was selected. Videos, sounds and missing files are listed as well.

`Edit text` is for small changes. They are saved in the project, not in the file.

### Templates
A template is a composition in which `{text}` and `{picture}` are replaced by the block. `Edit template` opens it in the area Motion Graphics, with the content of the selected block. There, `Template for` chooses the kinds of blocks as well. The changes apply to all blocks that use the template. `Edit only this one` makes a copy for the block, which is independent afterwards.

### Videos
![Videos](Images/Videos.png)

`Analyze` measures and searches for what the `Profile` of the folder contains: `Standard` measures the motion and the loudness, `Gaming, Lost Ark` also searches for health bars. The folder remembers its profile in the file `analysis.profile.json`, which also applies to the folders in it that do not have their own one. Another profile is used by the next analysis, results that already exist are kept until then. More about profiles is in the [README of the analysis and files](../Skmr.Editor.Material/README.md).

The videos are analyzed one after the other and the editor can be used meanwhile. The result is saved next to the video as `<video>.analysis.json`, `samples/AnalyzerSample` uses the same file. Videos that were analyzed before the loudness existed keep working. As soon as the rules use `Track::Loudness`, the area Director offers `Analyze` for them, which only adds the loudness of all sounds and keeps everything else.

The first track is the sound of the video, if it has any. A recording with several ones, for example the game and the microphone, has a row for each of them, see [Several sounds](../Skmr.Editor.Material.App/README.md#several-sounds). The Nonlinear Editor and the export only use the first one.

Below it, the timeline shows every track of the analysis as a curve, with the name that it has in the [rules of the director](../Skmr.Editor.Director/RULES.md). Below several sounds the curves of the loudness have the names of the sounds, `Track::Loudness_2` is shown when the mouse is above them. The highest value of each curve reaches the upper end of its row, the number next to the name is the value at the playhead.

## Compositions
![Template](Images/Template.png)

The list at the top of the area Motion Graphics switches between the motion graphics of the project. `+` creates a new one, `…` renames, duplicates or deletes the current one. Size and frame rate are the same for the whole project, each motion graphic has its own length.

`Template for` makes a motion graphic the template for all headings of a level or all pictures of the script. A kind of block has only one template, choosing another one replaces it.

`Add motion graphic` uses a motion graphic inside of the opened one, as a layer that begins at the playhead. It has its own `Text` and `Picture`, position, scale and opacity. Changes of the original apply everywhere it is used, `Edit` opens it.

The other areas always mean the video. Afterwards the area Motion Graphics continues with the same composition.

## Soundbooth
![Soundbooth](Images/Soundbooth.png)

Shows the passages of the script of the project, to read them aloud one after the other. The next one is already visible below the current one.

The list below `Script` contains the Markdown files of the project and of the opened folder, `Open folder…` opens another one. The chosen file becomes the script of the project, as with `Use this script` in the area Files. `↻` reads it again after it was changed in another program. The takes of the previous script stay in the project and appear again when it is chosen again.

| Action | While recording | Otherwise |
|---|---|---|
| `Space` | Stop | Play the take |
| `R` | Start again, what was recorded until then is lost | Record another take |
| `Enter` | Keep the take and record the next passage | |
| `↑` `↓` | | Other passage |

Every passage can have several takes. The newest one is used, `Use` chooses another one. The silence at both ends is cut off, the blue handles in the waveform correct that. The file always contains the whole take.

If the words of a passage are changed afterwards it is marked with `Text changed`, all other recordings stay as they are. Punctuation does not matter.

### Webcam
`Webcam` chooses a camera that films you while you speak, it is off by default. A small window shows its picture, mirrored as usual. It can be dragged to another corner. `Hide` removes it if it distracts you, the webcam still records. It only appears again on its own if the webcam has a problem. While a take is played, the window shows what was filmed.

The picture is a Matroska file (`.mkv`, VP8) without sound next to the WAV file of the take, with up to 1280x720 pixels. It begins at the same time as the sound and is as long. It is not mirrored. If the webcam fails, the sound is recorded nevertheless. The camera is only switched on while the area is open.

### Files
The takes are WAV files in the folder `<project> recordings` next to the project, therefore it has to be saved before. They are never deleted, also not after `Undo` or `Remove take`. Recording is only possible on Windows. Desktop apps need access to the microphone in its privacy settings.

## Director
![Director](Images/Director.png)

Creates the video from the script, the recordings and the files of the project. The voice decides how long everything is. A passage that is not recorded yet gets as much time as reading it aloud takes approximately.

Every row of the plan is a passage, every column becomes a track of the video. Columns at the left side cover the other ones. As long as nothing was chosen, the content comes from the script:

| Column | Content |
|---|---|
| Motion graphic | The headings and pictures before the passage, with the templates that are chosen in the area Files |
| Picture | Videos that are linked before the passage, otherwise the webcam. Gaps are filled with other videos of the project |

A click on a picture selects it, another one shows everything that can be there instead, also the [segments](#tags-markers-and-segments) of the videos. The plan keeps the times of a segment, changing it later in Files has no effect on a passage. `Automatic` goes back to the script, `Nothing` leaves the place empty. For motion graphics the text can be changed as well. What fills a gap is dimmed, it can become something else after the next change. If the script is changed, the choices stay with their passages like the takes.

The explorer contains the material. Without its check mark something is not used anymore, except where it was chosen for a passage. `Analyze` measures a video, afterwards gaps are only filled with the parts that the [rules](#rules) choose. Until then the whole video can be used.

The upper timeline is an example of the video, `Space` plays it. The lower one shows the whole video from which the selected clip comes, with the parts that the rules found, and the curves of the analyzer and of the rules. The buttons above it show or hide the curves, `Notes` contains the tags, markers and segments of the video, and dragging the name of a curve up or down changes their order. The blue area is the part that is visible, drag it to choose another one. This is possible for the first clip of a passage, the ones after it only fill the rest. The webcam always has to fit to the voice.

`Create video in Nonlinear Editor` replaces the clips of the video. It is a single step for `Undo`, and everything can be edited there afterwards. The plan stays, later changes in the Nonlinear Editor do not affect it.

### Rules
![Rules](Images/Rules.png)

The plan decides what is shown, the rules which parts of the videos may fill the gaps. The panel `Rules` is a tab next to `Plan`, and can be dragged beside it. The rules are written in a [small language](../Skmr.Editor.Director/RULES.md):

- A `var` becomes a slider in the settings. Moving it changes the number in the text.
- A `track` is a curve, the small picture next to it shows how it looks in the selected video. Filters behind `|>` change it.
- Everything above 0 in a `scene` can be used. Next to it is how many of them were found. Without any scene the whole videos can be used.

While you write, a list shows what is possible, `Ctrl` + `Space` opens it everywhere. `Enter` or `Tab` takes the selected entry, `Esc` closes the list. `Insert` adds complete lines. Errors are underlined, the first one is explained below the text, and probable typos can be corrected with a click. The example keeps its last state until all errors are gone. A tag, marker or segment that no video has is only a warning, because the rules can also be used in other projects.

The list above the text contains rules for common cases. The project always contains its own copy, `(changed)` shows that it is different from the original. `Save as…` writes it to a file (`.rules`) for other projects, `Open…` in the list reads one.

![Explanation of a value](Images/Explanation.png)

Hold the mouse above a curve or scene in the lower timeline to see how the result is calculated at this moment: every line of the rules with its current values, what the filters changed, what was measured, and the variables. What excludes the moment is red. If a curve belongs to several scenes, the first one is explained, the others when the mouse is above their own row.

If the rules find nothing in any video, the gaps stay empty. The number next to `scene` becomes orange then, usually the limit has to be moved. A camera on a tripod has a motion of about 1, one in a hand about 3, and most cuts have more than 10.

## Nonlinear Editor
![Nonlinear Editor](Images/NonlinearEditor.png)

The explorer at the left side shows everything that is already in the project, new files are added in the area Files. Drag something to a track, or double click to add it at the playhead. `Add from script` adds the motion graphics of all headings and pictures in the script one after the other, beginning at the playhead.

A video with sound becomes two clips, one with the picture and one with the sound on an audio track. They are a group: moving, trimming, splitting, duplicating or deleting one of them does the same with the other one, so that they stay synchronous. `Volume` of the clip with the picture is 0 then, because the sound comes from the other one. If there is already something else at this time on its audio track, the sound changes to another one.

Clips on upper tracks cover the ones below, clips on the same track fade into each other where they overlap. The video ends with its last clip. Everything about the selected clip is at the right side.

The bar above the timeline contains the tools. With `Edit` the mouse changes clips as described below. With `Select` it draws a frame that selects all clips it touches, and nothing can be moved by accident. `Ctrl` or `Shift` adds them to the ones that are already selected.

| Action | Input |
|---|---|
| Choose a tool | `V` for `Select`, `E` for `Edit` |
| Move a clip, also to another track | Drag it, `Alt` + arrow keys for single frames |
| Trim a clip | Drag its ends |
| Close the gap when clips are trimmed or deleted | `Ripple` above the timeline or `R`, see below |
| Snap to other clips, markers and the playhead | `Snap` above the timeline, `Shift` does the opposite while dragging |
| Fade from one clip to the next one | Drag a clip or its end over the end of its neighbour on the same track. The overlap is as long as the fade, the sounds of videos fade together with their pictures |
| Fade a clip in or out | Select it and drag the round handles in its upper corners, or enter `Fade in` and `Fade out` in its settings. The tracks below become visible, or black without any. The sound of a video fades with it |
| Change how a fade looks | Drag the handles of the curve in the settings of the clip, or choose one of the curves above it. The sounds follow the same curve |
| Split at the playhead | `S`, without a selection all clips there are split |
| Select several clips | `Ctrl` + click, or a frame with the tool `Select` |
| Edit clips together, or separately again | `Ctrl` + `G`, `Ctrl` + `Shift` + `G`, or right click |
| Duplicate, delete | `Ctrl` + `D`, `Delete` or `X` |
| Edit a motion graphic | Double click on its clip, or `Edit in Motion Graphics` at the bottom of its settings |
| Choose the picture of a motion graphic | `…` next to `Picture` in the settings of the clip shows the pictures of the area Files, `Browse…` any other one |
| Hide or mute a track | The symbol next to its name |
| Rename, move or delete a track | Double click on its name, right click |
| Add a track | `+ Track`, or drop something below the last one |

Projects from older versions have their elements directly in the video. They become a motion graphic when the project is opened, with one clip that shows it.

### Ripple
While `Ripple` is switched on, everything after a clip follows when the clip is trimmed or deleted, and makes space when it becomes longer. This happens on all tracks, so that picture, sound and titles still fit together. What begins before that place stays, for example music below the whole video.

All clips move by the same distance. If one of the tracks has less space, because a clip that stays is in the way, a part of the gap remains. `Undo` restores everything at once.

A button at the right end of every track shows whether it takes part. Click it to keep the clips of this track where they are, for example music that consists of several pieces. Changes on such a track do not move the others either. Clips that are in a group with one on another track still follow it, so that picture and sound stay synchronous.

### Cache
While the video is paused, its frames are rendered in the background, beginning at the playhead. The green line in the ruler shows which parts are ready and play smoothly, no matter how many clips, videos and motion graphics are visible there. This stops while the video is played or exported.

A change only affects the frames in which it is visible: another text renders its title again, the rest of the video stays green. After `Undo` the old frames are used again if they were not replaced yet. A file that was changed by another program is noticed at the next change in the project.

The frames are compressed in a temporary file that is deleted with the editor. It uses up to 8 GB, but not more than half of the free space. If that is not enough, the frames after the playhead are kept. `Cache` above the timeline switches it off and deletes all frames. The export does not use them, it always has the full quality.

## Fonts
`Font` of a text lists all installed fonts. `FontFile` is only needed for fonts that are not installed, it replaces the other font settings. The font folder of Windows can not be used there, because the file dialog shows no files in it.

## Videos
The element `Video` shows H.264, H.265, VP8 and VP9 from MP4, MOV, Matroska and WebM files. Not AV1, so that exported videos can not be opened again. HDR videos, for example of iPhones with Dolby Vision, are converted to the colors of normal screens. Videos of phones are turned as the MP4 or MOV file says. The files are read by the engine, FFmpeg is not needed.

`VideoStart` is the time in the video, in seconds, at which the layer begins. Trimming the beginning of the layer changes it, so that the picture stays at the same place in the timeline. The frame rates of video and composition can be different.

The sound of a video has to be AAC, only the first audio track is used. `Volume` is a percentage and can be animated, hidden layers are silent. The preview plays the sound with the default device and synchronizes the picture to it. The export mixes all layers to stereo AAC. A video whose sound is in another format can be exported after setting its `Volume` to 0.

The preview loads videos in the background and shows the previous picture until the new one is ready. The export waits for every frame.

## Timeline
`TimelineView` from [Skmr.Editor.UI.Components](../Skmr.Editor.UI.Components/README.md) contains ruler, playhead, zoom and scrolling and is shared by all areas. What it shows is an `ITimeline` with rows of the type `ITimelineRow`: `LayerRow` and `KeyframeRow` for motion graphics, `TrackRow` for the clips of the video, `GraphRow` for the analysis. A new kind of row can be used in every timeline.

In motion graphics:

| Action | Input |
|---|---|
| Animate a property | Stopwatch next to its name. Afterwards every change of the value sets a keyframe at the playhead |
| Move keyframes | Drag, `Alt` + arrow keys for single frames |
| Snap to other keyframes, layers or the playhead | Hold `Shift` while dragging |
| Select several keyframes | Drag a rectangle, `Shift` or `Ctrl` + click, `Ctrl` + `A` |
| Easing | Select a keyframe and drag the handles of the curve at the right side, or choose one of the curves above it. It applies until the next keyframe. Also with a right click, `F9` for easy ease |
| Copy, paste at the playhead, delete | `Ctrl` + `C`, `Ctrl` + `V`, `Delete` or `X` |
| Move or trim a layer | Drag its bar or the ends of the bar sideways |
| Change the order of the layers | Drag the name or the bar of a layer up or down, `Escape` to cancel |
| Move the playhead | Drag in the ruler, arrow keys, `Home`, `End` |
| Previous or next keyframe | `J`, `K` |
| Play | `Space` |
| Zoom, scroll sideways | `Alt` or `Ctrl` + mouse wheel, `Shift` + mouse wheel |
| Undo, redo | `Ctrl` + `Z`, `Ctrl` + `Y` |

Numbers can be changed by dragging them sideways (`Shift` for larger steps, on Windows the cursor is hidden and stays in place) or by clicking on them and typing. A click on a color opens its separate numbers.

The properties at the left side of the preview are the same controls as in the timeline and can be used in the same way.
