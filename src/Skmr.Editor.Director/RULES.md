# Rules for the director

**Status: draft for a decision, nothing of this is implemented in the project.** `NEW` marks everything that needs data or parts that do not exist yet. Language, evaluation and cuts by hand were tried with a throwaway prototype in C#, with made-up data and two analyzed test videos, but not with real recordings. The UI, the presets and changing graphics by hand are only thought through.

## Idea
A rule file describes which pictures form a scene, what happens to that scene and which graphics it gets. The director reads it together with one `VideoAnalysis` per video and returns scenes, clips and graphics as typed C# objects. It only knows `Skmr.Editor.Data`. The file looks like Python, but it is a description and not a program: nothing runs from top to bottom. After moving a slider, only the rules are evaluated again, the video is not analyzed again.

```python
bars = setting(3, min=1, max=10, label="Health bars at least")

scene fight when count(healthbar) >= bars:
    gap = 2s
    min_duration = 3s
    margin = 1s
    keep
    show "Fight title" at start for 3s:      # NEW: presets
        title = "Fight {number}"
```
`bars` is a slider in the UI. `when` is asked for **every picture**, matching pictures with interruptions of up to 2 s form a scene. The block is about **the whole scene**: it is in the film and gets a title, counted 1, 2, 3 in the finished film. This difference between picture and scene is the one thing to learn. Mixing them up is an error with a suggestion, not a wrong result.

## The language
| Construct | Meaning |
|---|---|
| `bars = setting(3, min=1, max=10, label="...")` | Value with a control in the UI. Number or duration: slider, needs `min` and `max`, whole steps if all three are written without decimals. `True`/`False`: check box, text: text field |
| `enemies = count(healthbar)` | Name for a fixed value or a value of a picture, not a variable. Here the number of health bars. Values of a scene can not be named |
| `scene fight when <condition>:` | Matching pictures become scenes |
| `scene visit per <text>:` | One scene for every run of pictures with the same text, such as a place. `gap` only closes missing values, another text always ends the scene. Only useful with text data (NEW) |
| `gap`, `min_duration`, `max_duration`, `margin` | As in `SceneFinder`, durations are measured without the margin. `max_duration` (NEW) shortens to the middle. **Not written means 0 or no limit**. A negative `margin` makes the scene smaller |
| `score = ...` | Which scenes are better, if the film has a maximum length. All scenes share one scale |
| `keep`, `drop` | Into the film, or out of it. With neither, the scene is only marked: visible in the UI, and it can carry graphics. `if`, `elif` and `else` around them and `show` decide once per scene |
| `show "Preset" at start for 3s:` | Fills a motion graphics preset, one line per parameter. Without `at` from the start, without `for` until the film leaves the scene. The same preset only once per scene |
| `film:` | The finished film: `order = time` or `score`, `max_length`, `show` |
| `fight` in a condition further down | True for pictures within a scene of this name, including its margin. Scenes that are too short do not count |
| `"Fight {number}"` | Inserts a name with a number or text, numbers with at most two decimals. Calculated values are passed to the preset as a parameter of their own |

Analysis data is written in snake_case (`Healthbar` becomes `healthbar`). There are four types of values: number, duration (`500ms`, `2s`, `1.5min`, `1h`), text and condition. Things found in the picture, such as `healthbar`, are not a value and only work in `count(...)`. `min_duration = 2` and `2s + 1` are errors, `duration / 10s` is a number.

- **Constant:** needed by all options except `score`. Settings belong here, constants can be used everywhere.
- **One value per picture:** needed by `when` and `per`. Analysis data, `count(...)` and scenes from above belong here.
- **One value per scene:** needed by `score`, `if` and `show`. `start`, `end` and `duration` (all with the margin) and, for graphics, `number` are known. In `film:` the first three mean the finished film.

Only a function over time leads from picture to scene: `highest`, `lowest`, `average`, `first`, and `share(condition)` from 0 to 1. `number` is only known after cutting, so `score` can not use it, and an `if` with `number` can only contain `show`.
```
file       = { definition | scene | film }              every statement is one line, blocks are indented with spaces
                                                        and contain at least one line, film exists at most once
definition = NAME "=" ( expr | "setting" "(" ["-"] literal { "," ( "min" | "max" | "label" ) "=" ["-"] literal } ")" )
scene      = "scene" NAME ( "when" | "per" ) expr ":" { option | action }
option     = ( "gap" | "min_duration" | "max_duration" | "margin" | "score" ) "=" expr
action     = "keep" | "drop" | show | "if" expr ":" { action } { "elif" expr ":" { action } } [ "else" ":" { action } ]
show       = "show" TEXT [ "at" expr ] [ "for" expr ] [ ":" { NAME "=" expr } ]
film       = "film" ":" { "order" "=" ( "time" | "score" ) | "max_length" "=" expr | show }
expr       = as in Python: or, and, not, < <= > >= == != (also 1 < motion < 5), + -, * /, unary -, ( expr ), literal, NAME, NAME "(" expr ")"
literal    = NUMBER [ "ms" | "s" | "min" | "h" ] | TEXT | "True" | "False"
```
**Where the resemblance to Python ends:**
- The order of the rules decides nothing, there is no "the later line wins". A name only has to be defined above its use, and only once.
- `calm = motion < 0.5` is not calculated once, it holds for every picture. `if` asks once per scene, never per picture. `keep` does not end anything.
- **Missing is not `False`.** `Motion` has no value for the first picture. A comparison with it is unknown and does not match, also after `not`, like `bool?` with `&`, `|` and `!` in C#. `else` applies whenever the condition is not true.
- `highest(motion)` works over time and is therefore not called `max`. `{number}` needs no `f` before the text. `for 3s` is a duration. There are no loops, own functions, lists or imports. The files end with `.rules`, Python tools do not understand them.

## How it is evaluated
Steps 1 to 5 look at one video at a time.
1. **Match.** A picture is valid until the next one, but for at most two intervals, so missing pictures stay a gap. The last one is valid for one interval.
2. **Find scenes.** Close interruptions up to `gap`, leave out what is shorter than `min_duration`, shorten to `max_duration`. This is the *core*, functions such as `highest` only look at it. Then add `margin` and join scenes of the same rule that touch (with `per` only for the same text). If a negative margin leaves nothing, the scene counts as too short.
3. **Decide.** Evaluate the block once per scene. Within one scene `drop` beats `keep`.
4. **Combine.** Kept scenes that touch or overlap become one *clip*, no matter from which rules. Then everything dropped is cut out. **Drop always wins**, exceptions belong in the condition: `when motion < 0.1 and not fight`. A clip can have several parts afterwards, but stays one unit.
5. **Apply cuts by hand.** They beat every rule.
6. **Choose.** With `max_length`, parts kept by hand come first, they are never shortened. Then clips are taken by the highest score of their scenes, for equal scores the earlier one. A clip that does not fit is **shortened at its end**. If long clips were always skipped, a slider that joins several fights could suddenly empty the film.
7. **Order** by `time` (videos as in the project, then time within the video) or `score`. The parts of a clip stay together.
8. **Place graphics**, because only now their time and `number` are known.

**No splinters.** Whenever steps 4 to 6 cut something off, the rest only stays if it still contains `min_duration` of a core, or 1 s if no `min_duration` is written.

**Graphics.** `at` is a time in the recording. If it was cut out, the graphic begins at the next visible moment of its scene, without one it is left out. `end - 3s` can therefore disappear when a clip is shortened. `for` is the time the viewer sees it. A graphic ends at the latest when the film leaves the scene, or when the next graphic of the same preset begins. It is left out with a note if less than half of its time would be visible, or if a value is missing, instead of showing "Welcome to ". Different presets can be visible at the same time, so they need different places in the picture. Rules supply data, the preset decides about font, place and animation.

**Several videos.** Scenes never cross videos, but `max_length`, `score`, `order` and `number` apply to all videos together. A `per` scene with the same text as the one before it in the film does not show its graphics again. Ten recordings from Rome in a row get one title.

## Examples
**Game.** Works with today's data except `show`.
```python
bars = setting(3, min=1, max=10, label="Health bars at least")
pause = setting(2s, min=0s, max=15s, label="Pause within a fight")
length = setting(8min, min=1min, max=30min, label="Longest film")
enemies = count(healthbar)

scene fight when enemies >= bars:
    gap = pause
    min_duration = 3s
    margin = 1s
    score = highest(enemies) + duration / 60s
    keep
    show "Fight title" at start for 3s:         # NEW: presets
        title = "Fight {number}"
        enemies = highest(enemies)
    if highest(enemies) >= 8:
        show "Big fight" at start + 3s for 2s   # NEW: presets

scene menu when motion < 0.1 and enemies == 0:  # a still picture, a real menu detector would be better
    min_duration = 2s
    drop

film:
    max_length = length
    show "Credits" at end - 4s for 4s:          # NEW: presets
        title = "Lost Ark"
```
Example: 4 health bars at 20-32 s (9 of them at 24-27 s), 3 at 33-41 s, 5 at 100-101 s, 6 at 200-210 s and 216-230 s, in between an open menu. The film contains 19-42 s, 199-210 s and 216-231 s, 100-101 s is too short. With `pause` at 6 s the last two are one fight and one clip with two parts, the menu is still cut out. With `bars` at 7 only 23-28 s remain.

**Vacation.** `calm` and `action` work with today's data. The title appears at the first moment of a place that is really in the film.
```python
still = setting(0.5, min=0.1, max=3, label="Calm up to")
hectic = setting(5, min=2, max=20, label="Hectic from")

scene calm when motion <= still:
    gap = 0.5s                                  # a single shaky picture does not end the shot
    min_duration = 3s
    max_duration = 6s
    score = 1 - average(motion) / still         # 0 to 1, the calmer the better
    keep

scene action when hectic <= motion <= 30:       # above that it is probably a cut or a covered lens
    gap = 1s
    min_duration = 1.5s
    max_duration = 8s
    margin = 0.5s
    score = (average(motion) - hectic) / (30 - hectic)
    keep

scene visit per place:                          # NEW: place, from metadata and a lookup of names
    gap = 10min                                 # GPS is missing now and then
    show "Place" at start for 4s:               # NEW: presets
        name = first(place)

film:
    max_length = 3min
```
`max_length` only looks at the score. It does not make sure that every place or a mixture of calm and hectic shots is in the film, see the open decisions.

**Essay.** Everything is kept, rules only take something away. It needs speech recognition to be useful. Until then `silent when motion <= 0.1` is a rough replacement for recordings of slides, not for a person who talks calmly. Chapters (NEW) would work like the place above, with `scene topic per chapter:`.
```python
silence = setting(0.6s, min=0.5s, max=3s, label="Cut pauses from")

scene recording when True:                      # one scene per video
    min_duration = 0.5s                         # no shorter rests between two pauses
    keep

scene silent when not speech:                   # NEW: speech
    min_duration = silence
    margin = -0.2s                              # leaves a short breath on both sides
    drop

scene boring when motion < 0.2:                 # neither keep nor drop: marks where another picture is needed
    min_duration = 20s

film:
    show "Headline" for 5s:                     # NEW: presets
        text = "Why games feel slow"
```

## Settings in the UI
- A workflow is a rule file with its presets. Every project gets **its own copy**, so a slider never changes another project. "Save as workflow" writes it back.
- The text is the only place for the values. A slider replaces the number in `setting(3, ...)`, everything else in the text stays as it is. A drag is one undo step, as `DocumentViewModel.Commit` already does it for other changes.
- The bar has one row per scene name, with kept, too short, dropped and no space in different colors, and the curve of the value (`count(healthbar)`) with its limit as a line. While dragging, clips that disappear stay as an outline.
- Everything is evaluated again while dragging. One hour of video (18,000 pictures) took about 30 ms in the prototype.

## Result and manual changes
```csharp
public readonly record struct VideoId(Guid Value);
public readonly record struct TimeRange(TimeSpan Start, TimeSpan End);
public record SourceVideo(VideoId Id, string Name, VideoAnalysis Analysis);

public enum SceneState { TooShort, Marked, Kept, Dropped, Removed, NoSpace }    // Removed: by hand, NoSpace: max_length
public record Scene(string Name, VideoId Video, TimeRange Range, IReadOnlyList<TimeRange> Cores, double? Score, SceneState State, string? DroppedBy);
public enum PartOrigin { Rules, ByHand, NextToEdit }
public record ClipPart(TimeRange Source, TimeRange Settles, TimeSpan FilmStart, PartOrigin Origin);
public record Clip(VideoId Video, IReadOnlyList<ClipPart> Parts, IReadOnlyList<Scene> Scenes, bool IsShortened);

public abstract record Value;                                      // only NumberValue, DurationValue, TextValue, ConditionValue
public record Argument(ParameterInfo Parameter, Value Value);      // PresetInfo and its ParameterInfo (name, type) come from the UI
public record Graphic(PresetInfo Preset, TimeRange FilmRange, IReadOnlyList<Argument> Arguments, Scene? Scene);    // no scene: from film

public abstract record ManualEdit;
public record ClipEdit(VideoId Video, TimeRange Decided, IReadOnlyList<TimeRange> Kept) : ManualEdit;
public record GraphicChange(bool IsHidden, TimeSpan? Offset, TimeSpan? Duration, IReadOnlyList<Argument> Arguments);
public record SceneGraphicEdit(VideoId Video, string Scene, TimeRange Range, string Preset, GraphicChange Change) : ManualEdit;
public record FilmGraphicEdit(string Preset, GraphicChange Change) : ManualEdit;

public record DirectorResult(IReadOnlyList<Scene> Scenes, IReadOnlyList<Clip> Clips, IReadOnlyList<Graphic> Graphics,
    IReadOnlyList<ManualEdit> UnusedEdits, IReadOnlyList<Problem> Problems);

var rules = RuleFile.Parse(text, availableData, presets);   // Problems, Settings, UsedData (only these detectors have to run)
var result = rules.Direct(videos, edits);
```
**The result is never edited.** Manual changes are an input of every evaluation. Scenes have no lasting number or id, because the third fight is another one after every slider. A change remembers the time in the recording instead.

**Cuts.** Within `Decided` only `Kept` is visible, whatever the rules say. Deleted: `Kept` is empty, trimmed: one range, split: two. So no scene has to be found again. Three rules make this reliable:
- `Decided` is `ClipPart.Settles`: the part before `max_length` shortened it, and also what `max_duration` left out around it, but nothing that belongs to another visible part. Otherwise the hidden rest of a deleted fight would move up at once.
- If a part is made longer, `Decided` grows with it. Adding a moment that no rule found is `Kept = Decided`.
- Where cuts overlap, the newest one wins within its own `Decided`.

Example: a fight with the core 11-19 s, visible as 10-20 s, `min_duration` 3 s:

| By hand | Afterwards | Result |
|---|---|---|
| deleted | `margin` from 1 s to 3 s | stays gone, 8-10 and 20-22 are only margin |
| deleted | larger `gap` joins it with a fight at 26-60 s | 10-20 stays gone, 20-61 is visible |
| trimmed to 12-18 | trimmed again to 13-17, or deleted | 13-17, or gone |
| trimmed to 12-18 | `bars` higher, not found anymore | 12-18 stays, its automatic title disappears |
| trimmed to 12-18 | `bars` lower, the core is now 5-25 s | 4-10, 12-18 and 20-26, the two new parts are marked as new |
| made longer to 8-22 | `bars` lower, the core is now 5-25 s | 4-8, 8-22, 22-26, nothing twice |
| deleted, a fight of 40 s shortened to 20 s by `max_length` | | all 40 s are gone, the next best clip moves up |
| deleted, a still shot of 20 s shortened to 6 s by `max_duration` | "Calm up to" higher, the shot is now 32 s long | stays gone |

One case remains: if such a shot grows much further, another piece of it can appear. It is marked as new. Parts kept by hand may exceed `max_length`, with a warning.

**Graphics by hand.** Hide, move, make longer or change a parameter. Only what was changed is fixed, the rest still follows the rules, `Offset` is relative to the automatic start. The edit belongs to the scene with the same name and the largest overlap, at least half of the shorter range, for a tie the earlier one. If a slider joins two edited fights, the edit with the larger overlap wins. A graphic can also be turned into a normal layer, but then it stands at a fixed time of the film and **does not follow the cut anymore**.

Everything edited has "Back to the rules". Edits without effect are listed and never deleted, they work again when the slider goes back. Renaming a scene in the text disconnects its graphic edits, but no cuts. **Not possible:** moving clips by hand, and taking changes from the finished motion graphics project back into the rules.

## Errors
```
3:24  Unknown name 'helthbar', did you mean 'healthbar'?
8:20  min_duration needs a duration such as 2s, but this is a number
10:8  'motion' has a value for every picture, 'if' needs one for the scene, for example highest(motion) or average(motion)
15:9  "Fight title" has no parameter 'titel', did you mean 'title'?
```
- All errors are collected with line and column. With an error nothing is evaluated: the last valid result stays visible in grey and the sliders are off. Only if a slider itself caused the error, for example `min_duration` above `max_duration`, they stay usable to move it back.
- Also errors: an empty block (usually wrong indentation), a second `film`, a default outside of `min` and `max`, a preset twice in one scene.
- An own name can not be the same as analysis data or a word of the language. Otherwise `motion = 3` would silently change what `motion > 5` means. New data can therefore collide with an old file, but with an error and not silently.
- `max_length` and `order = score` need a `score` in every scene with `keep`. A division by zero is unknown, and an unknown score counts as the lowest, with a note. A rule that finds nothing is not an error, the UI shows "0 scenes".

A typo can only be recognized if it is known what could exist, and **today it is not**: `IVision` has no name, and an analysis without health bars looks the same as one that never searched for them. NEW in `Skmr.Editor.Data`: `DataInfo(Name, Kind, Description)` with the kinds feature, number, text and condition. Every `IVision` and `IMeasurement` states what it supplies, `VideoAnalysis` stores the list. Then three cases stay apart: unknown name (error in the text), video analyzed without it (error for this video, "analyze again"), no value for this picture (normal).
**New data** is a `DataInfo` and a detector, the language does not change. But `FrameInfo` only has features and `float` measurements today, it needs typed values for texts and conditions. `IVision` and `IMeasurement` only receive pictures, so speech and metadata need a new kind of detector whose result is added to the pictures. The project stores the **version** of the language, it only increases when old files would mean something else.

## What works today, what is missing
- **Exists:** health bars and motion. `SceneFinder` already does `gap`, `min_duration` and `margin` for one rule.
- **NEW, but today's data is enough:** the language, clips, `max_length`, cuts by hand (director), rows, curve, sliders and several videos in a project (UI). With this, films can be cut from health bars and motion.
- **NEW, needed for every `show`:** presets with parameters in the UI. Until then every preset is unknown, so `show` is an error.
- **NEW data:** `DataInfo` and typed values per picture are small. The input for sound and metadata and the detectors for speech, chapters and places are probably the largest part.
- **Left out on purpose:** values that change while a graphic is shown, positions of features, transitions, music, title cards with their own time (graphics always lie above a clip), relations between scenes ("after a fight"), a separate voice track with other pictures.

## Own language or real Python
| | Own language | IronPython, Python.NET |
|---|---|---|
| Work | About 1,000 to 1,300 lines plus tests (the prototype has about 750 dense ones), ours to maintain | A package and a binding, Python.NET also needs a CPython |
| Power, documentation, editors | Small on purpose, only what we write | Everything, IronPython at language level 3.4 |
| Typos, types, sliders, needed detectors | Known from the text, before evaluation | Only by running it with conventions, or with a check of our own on top |
| C# side, files from others | Defined classes, a file can only make a bad film | `dynamic` or conversions, a file can run any code |

**Recommendation: own language.** The UI has to understand a file without running it. The limit against growth: what a rule can not express becomes a measurement in C#, not a new language feature. If rules regularly need loops or own functions, this decision was wrong, but result, cuts and UI could be used with Python as well. Python fits better in front of the director, for example for speech recognition.

## Build steps
Lexer and recursive parser by hand, no package. The syntax tree consists of records with line and column. A binder checks names, types and levels and creates typed functions such as `NumberExpression<Picture>` or `NumberExpression<SceneContext>`, so C# prevents mixing up the levels as well.
1. Useful without any language: add `DataInfo` and **fix a bug in `SceneFinder`**: it assumes that a picture lasts exactly `Interval`, but at 23.976, 24 and 29.97 fps the pictures are slightly further apart than 0.2 s. With `MaximumGap = 0`, as `calm` in `AnalyzerSample` uses it, a still shot breaks into single pictures and nothing is found. `Motion` depends on the interval as well, so videos with different intervals need a warning.
2. `scene ... when` with options, `keep`, `drop`, `if`, settings and errors. `AnalyzerSample` takes a rule file. This replaces `SceneFinder`, `IScoreing` with its two classes and today's `Scene`. Measurements are `float`, numbers in the text have to be compared so that `motion <= 0.1` also finds exactly 0.1.
3. `film`, `score` and cuts by hand, with a test for every row of the table of cuts (the cuts of all rows already work in the prototype, marking new parts was not tried). Now it is clear whether the language is worth it, before the UI depends on it.
4. Rows, curve and sliders in the UI, clip parts as `Video` layers. Every layer opens its file itself today, many clips need to share it.
5. Presets with parameters and `show`, afterwards new data and `per`.

## Open decisions
| Question | Recommendation |
|---|---|
| An own language, although it has to be maintained and has no loops? | Yes |
| Does `drop` always win, or the later rule as in a script? | `drop`, so the order of the rules never matters |
| Slider values in the text or beside it? Beside it allows "reset" and one workflow for several projects, but a default changed in the text then has no effect while a stored value exists | In the text, with a copy per project |
| Does a trimmed clip stay if no rule finds it anymore? After many trims a slider has little effect | Yes, with a visible pin and "Back to the rules" |
| New parts next to a cut by hand: show or hide? | Show and mark them |
| A clip is too long for `max_length`: shorten or leave out? | Shorten, first simply at the end, even if this cuts off the end of a fight. Only clips kept by hand may exceed the length |
| Texts like `"Fight {number}"` in the rules, or only in the preset? | In the rules, but only names. Numbers can also be passed on their own |
| Should `max_length` spread the film over places, videos or kinds of scenes? Today it only looks at the score | Later, first see with real videos what is missing |
| Do several videos compete for one length, or does each get a share? | Compete, a share later if one video takes everything |
| Which data comes next, speech (essay) or places (vacation)? | Speech, the essay is hardly useful without it |
