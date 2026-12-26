# Style guide
How programs of Skmr.Editor look. The colors are in [Palette.cs](Palette.cs), and [EditorTheme.cs](EditorTheme.cs) uses them for the controls of Avalonia.

![Colors and controls](Images/StyleGuide.png)

## Use it in a program
```csharp
EditorTheme.Apply(application);      // instead of adding the FluentTheme
```
Everything below then works without further settings. The theme is always dark and does not depend on the accent color of the operating system.

## Colors
**Surfaces** become lighter the closer they are to the user.

| Color | For |
|---|---|
| `Track` | What is worked on: timelines, text, the space around a picture |
| `Background` | Panels around it |
| `Item` | Buttons and cards on a panel |
| `Border` | Lines of one pixel between panels |
| `Popup` | Menus, tool tips and lists above everything else |
| `Groove` | Empty part of a slider, controls that are disabled |

**Text** is `Text`. Labels, units and explanations are `DimText`, problems `Error`.

**Interaction** has one color, so that it is visible what can be changed.

| Color | For |
|---|---|
| `Accent` | Values of sliders, checked boxes, the focused field, the playhead, everything that is switched on |
| `AccentHover` | The same below the mouse |
| `OnAccent` | Text and symbols on the accent. Light text can not be read there |
| `Selected` | Background of selected rows and selected text. The text on it stays light |

**Content** has a color for each kind, in the timeline as well as in lists: `Layer` for pictures and videos, `Graphic` for motion graphics, `Sound` for everything that can be heard. What is drawn on it, and the frame of selected clips, is `Accent`, `GraphicAccent` or `SoundAccent`. `Snap` shows where something snaps to and what still has to be done, `Cached` what is already rendered.

## Rules
- Colors always come from `Palette`. A new one gets a name for its purpose, not for how it looks.
- Not more than one button in a panel is the most important one: `Palette.SetAccent(button)`.
- Buttons that can be switched on use the same method: `Palette.SetAccent(button, isOn)`. Do not set `Foreground` for it, the theme also knows the colors below the mouse. Small pictures to choose from, such as the curves of a fade, use `Selected` instead, because they are drawn in the color of the text.
- Names that the user chose, such as tags, are round: `Palette.CreateChip`. A chip that filters a list is switched on with `Palette.SetAccent` as well.
- Texts of menus and buttons that contain a name of the user need `Palette.Escape`, otherwise its first underscore disappears. `CreateButton` and `CreateChip` already do it.
- Buttons, sliders and check boxes in the editor are not `Focusable`, otherwise the space key would press them instead of playing.
- Text in panels is 12 high, in small controls and explanations 11. Titles are 12 and semi-bold: `Palette.CreateTitle`. `FontSize` has to be set for it, controls without it have the 14 of the FluentTheme, which only dialogs use.
- Colors and sizes for all controls of a kind belong to `EditorTheme`, not to `Resources` of a single control.

- Panels in a `DockView` have no title of their own, the tab already shows the name. Tabs and the space next to them have the color of the panel, without lines. A circle in the accent color shows who gets a key: filled for the panel that was clicked, empty for the one with key priority, which gets what the clicked one does not use.

## Structure of a program
| Part | Class |
|---|---|
| Menu at the left side that switches between the areas | `SideMenu` |
| Page to choose one of several things, such as the workspace | `CardPage` |
| Panels of an area, which the user can move | `DockView` |

They only know the values that they show, what happens with them is decided by the program:
```csharp
var menu = new SideMenu<Area>([new(Area.Files, "Files", "M2,4 H8 L10,6 H18 V16 H2 Z")], open);
menu.Show(Area.Files);
```

## Change a control
The names of all colors of a control are in the [source of the FluentTheme](https://github.com/AvaloniaUI/Avalonia/tree/11.3.0/src/Avalonia.Themes.Fluent), for example `SliderThumbBackground` in `Controls/Slider.xaml`. Those that are set in `EditorTheme` replace the original ones:
```csharp
Resources["SliderThumbBackground"] = Palette.Accent;
```
Most controls need nothing, they use the accent and the text color that the theme gets at its start.
