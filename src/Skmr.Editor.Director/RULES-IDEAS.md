# Ideas for the rules of the director

**What exists is described in [RULES.md](RULES.md), this is a collection of ideas for later.** The examples were written before the language was built and use an older form of scenes. What it means today:

| Here | Today |
|---|---|
| `var("Label") limit: f32 = 0.5 in 0.1..5` | `var limit: f32 = 0.5 { }` with `label` and `range` in the block |
| `scene fight when attention >= limit { ... }` | `scene fight = attention { }`, the limit is the filter `AtLeast` of the track |
| `min_duration`, `margin` in the block | filters of a track, `MinDuration` and `Margin` |
| `gap` | no fixed length, `MovingAverage` or `Margin` close gaps, `join` could follow |
| `score = ...` | the average value of the scene itself, higher is better |
| `film`, `max_length` | exists, but scenes are never shortened. Shortening them to their best part or a limit per kind of scene could follow |
| `keep` | not needed, every scene is in the film. One that is only marked needs a word of its own, such as `mark` |
| `drop` | multiply or subtract a track |
| filters anywhere in an expression, `a <= x <= b` | filters only at the end of a track, two comparisons with `&&` |

Proposal for graphics, not decided: no `show ... at ... for ...`, but values as everywhere else. Without `start` and `duration` a graphic is visible for the whole scene, `visible` works as for scenes:
```
scene fight = attention * moving {
    MotionGraphics::FightTitle {
        start = Scene::Start
        duration = 3s
        title = "Fight {Scene::Number}"
    }
    MotionGraphics::Intense {
        visible = attention > 3
    }
}
```

The block of a scene is meant for what happens with it, such as `show`. The ideas were tried with a throwaway prototype, with made-up data and two analyzed test videos. `NEW` marks what needs data or parts that do not exist yet.

## Idea
A rule file describes which pictures form a scene, what happens to that scene and which graphics it gets. The director reads it together with one `VideoAnalysis` per video and returns scenes, clips and graphics as typed C# objects. It only knows `Skmr.Editor.Data`. The file looks a little like Rust and Go, but it is a description and not a program: nothing runs from top to bottom. After moving a slider, only the rules are evaluated again, the video is not analyzed again.

```rust
var("Attention at least") limit: f32 = 0.5 in 0.1..5

track attention = count(Feature::Healthbar) |> Filter::MovingAverage(30s)

scene fight when attention >= limit {
    min_duration = 3s
    keep
    show MotionGraphics::FightTitle at start for 3s {     // NEW: presets
        title = "Fight {number}"
    }
}
```
1. The analyzer supplies **tracks**: one value for every picture, such as the number of health bars.
2. **Filters** change a track. The moving average closes the gaps between two attacks, and moments with many health bars last longer than others.
3. `when` is asked for **every picture**, matching pictures form a scene. The block is about **the whole scene**: it is in the film and gets a title, counted 1, 2, 3 in the finished film.

`limit` is a slider in the UI. The difference between picture and scene is the one thing to learn. Mixing them up is an error with a suggestion, not a wrong result.

## The language
| Construct | Meaning |
|---|---|
| `var("...") bars: i32 = 3 in 1..10` | Value with a control in the UI. The text is its label, without `("...")` the name is shown. `i32` (whole steps), `f32` and `Duration`: slider, needs a range that includes both ends. `bool`: check box, `String`: text field |
| `let pause = 2s` | Name for a fixed value. Directly inside a scene also for a value of this scene, such as `let top = highest(attention)`, only known there |
| `track calm = Track::Motion <= 0.5` | Name for something with a value for every picture. Not a variable, it is only defined once |
| `filter Name(input: Track, ...) { ... }` | Own filter, see below |
| `scene fight when <condition> { }` | Matching pictures become scenes |
| `scene visit per <text> { }` | One scene for every run of pictures with the same text, such as a place. `gap` only closes missing values, another text always ends the scene. Only useful with text data (NEW) |
| `gap`, `min_duration`, `max_duration`, `margin` | Interruptions to close, limits of the length, and time added on both sides. Durations are measured without the margin. `max_duration` (NEW) shortens to the middle. **Not written means 0 or no limit**. A negative `margin` makes the scene smaller |
| `score = ...` | Which scenes are better, if the film has a maximum length. With a track, the scene gets its average, and a clip that is too long keeps its best stretch. All scenes share one scale |
| `keep`, `drop` | Into the film, or out of it. With neither, the scene is only marked: visible in the UI, and it can carry graphics. `if` and `else` around them and `show` decide once per scene |
| `show MotionGraphics::Name at start for 3s { }` | Fills a motion graphics preset, one line per parameter. Without `at` from the start, without `for` until the film leaves the scene. The same preset only once per scene |
| `film { }` | The finished film: `order = time` or `score`, `max_length`, `show` |
| `fight` in a condition further down | True for pictures within a scene of this name, including its margin. Scenes that are too short do not count |
| `"Fight {number}"` | Inserts a name with a number or text, numbers with at most two decimals. Calculated values are passed to the preset as a parameter of their own |

**Where names come from.** Everything with `::` comes from the program, everything without from this file. So new data can never collide with an own name.

| | |
|---|---|
| `Track::Motion` | Value for every picture from the analyzer. There can be any number of them, `Track::Attention` or `Track::Speech` would only be further names |
| `Feature::Healthbar` | Something found in the picture, only works in `count(...)` |
| `Filter::MovingAverage(30s)` | Predefined filter |
| `Geo::Country(Track::Location)` | Function that turns a location into a name (NEW) |
| `MotionGraphics::FightTitle` | Preset from the UI. "Fight title" is written without the space |

The types are named as in Rust: `i32` and `f32`, `Duration` (`500ms`, `2s`, `1.5min`, `1h`), `String`, `bool` (`true`, `false`) and `Location` (NEW, latitude and longitude together, so they can not be mixed up). A location only comes from the analyzer and is only useful for `Geo::`. `min_duration = 2` and `2s + 1` are errors, `duration / 10s` is a number. An `i32` can be used wherever an `f32` is needed, and a division always results in an `f32`, so `1 / 2` is not 0. Each value exists on one of three levels:
- **Fixed:** `var` and `let`. Needed by all options except `score` and by filters.
- **For every picture:** `track`, `Track::`, `count(...)` and scenes from above. Needed by `when` and `per`.
- **For the scene:** needed by `if` and `show`. `start`, `end` and `duration` (all with the margin) and, for graphics, `number` are known. In `film` the first three mean the finished film.

Only a function over time leads from picture to scene: `highest`, `lowest`, `average`, `first`, and `share(condition)` from 0 to 1. `number` is only known after cutting, so `score` can not use it, and an `if` with `number` can only contain `show`.

### Filters
A filter turns a track of numbers into another one, always for a whole video. `|>` hands the track on, so several filters read from left to right:
```rust
track attention = count(Feature::Healthbar)
    |> Filter::MovingAverage(30s)
    |> Filter::FadeOut(5s)
```
| Filter | Result | Useful for |
|---|---|---|
| `Filter::MovingAverage(30s)` | Average of 15 s before and 15 s after | Closes gaps, short flashes disappear, many health bars last longer |
| `Filter::Peak(10s)` | Highest value of 5 s before and after | Closes gaps without making the peak lower |
| `Filter::FadeOut(5s)` | Rises at once, falls by 1 every 5 s | Only keeps what comes **after** a peak, the higher it was the longer |
| `Filter::Normalize()` | From 0 to 1, for this video | Brings different tracks to one scale. The best moment of a boring video also becomes 1 |

`MovingAverage` is the `Score.Smooth(15)` of the old director from 2022, with the number of health bars once per second. Only the scale is different: the old one divided by 15 instead of 30, so its threshold of 1 is 0.5 here. In the prototype both select the same seconds, except in the first and last 15 s of a video, where the old one counted missing seconds as 0.

**Own filters** combine others and can calculate. They are used without `Filter::`, and never call themselves:
```rust
filter Afterglow(input: Track, window: Duration, strength: f32) {
    strength * input |> Filter::MovingAverage(window) |> Filter::FadeOut(5s)
}

track attention = count(Feature::Healthbar) |> Afterglow(30s, 2)
```
**Several score tracks** are combined by calculating. All of them can be used, also different ones for different scenes:
```rust
var("Weight of speech") talking: f32 = 0.4 in 0..1

track fighting = Track::Attention |> Filter::Normalize()                    // NEW: track
track voice = Track::Excitement |> Filter::MovingAverage(10s) |> Filter::Normalize()    // NEW: track
track interest = (1 - talking) * fighting + talking * voice
```
**What the moving average does** with `limit` at 0.5 and a fight at 100-110 s: with 1 health bar nothing is kept, with 2 it is 93-118 s, with 4 it is 89-121 s, with 9 it is 87-123 s. Two fights of 15 s with 4 health bars and 20 s between them become one scene, with 1 health bar they stay two of 15 s. The price is a lead of several seconds before the fight, where `at start` puts the title as well. A single flash of 9 health bars for 2 s already becomes a scene of 29 s.

A new filter with its own calculation, not only a combination, is a small class in C# (`ITrackFilter` with one method, registered in `Binder`). It then exists in every rule file.

`gap` or filter? `gap` closes every interruption up to a fixed length, no matter how strong the fight was. A filter weighs both. They can be combined.

### Places from geo data
NEW: `Track::Location` and the lookup of names. Every country becomes a scene, its name goes to the preset:
```rust
track country = Geo::Country(Track::Location)

scene abroad per country {
    gap = 10min                                             // GPS is missing now and then
    let country_name = first(country)
    show MotionGraphics::CountryTitle at start for 4s {     // NEW: presets
        title = "Welcome to {country_name}"
        code = first(Geo::CountryCode(Track::Location))     // for a flag
    }
}
```
| Function | Result |
|---|---|
| `Geo::Country(...)` | Name of the country |
| `Geo::CountryCode(...)` | Two letters such as `IT`, the same in every language. Better for conditions than the name |
| `Geo::City(...)` | Nearest larger place |

- They return a `String` on the same level as the location: for every picture with `Track::Location`, for the scene with `first(Track::Location)`. Without a location, or at sea, the value is missing and the title is left out.
- The title comes again when the country changes, not with every video.
- **Location:** phones usually store one place per video, which then holds for all its pictures. Some action cameras and drones store a whole track. The readers of the engine do not read either of them yet.
- **Names:** looked up offline, so no location is sent to a service. Countries need a file with borders, cities a larger list of places, both with a license that fits the project. The director only knows the interface `IPlaceNames`, the data lies outside of it. Videos from Immich could bring the names it has already found.
- Open: the language of the names (probably a setting of the project), and places close to a border, where `gap` does not help against jumping back and forth.

### Grammar
```
file       = { var | let | track | filter | scene | film }      a statement ends with its line, except before |>
var        = "var" [ "(" TEXT ")" ] NAME ":" type "=" value [ "in" value ".." value ]    value is a literal, also negative
let, track = ( "let" | "track" ) NAME "=" expr
filter     = "filter" NAME "(" NAME ":" "Track" { "," NAME ":" type } ")" "{" expr "}"
scene      = "scene" NAME ( "when" | "per" ) expr "{" { let | option | action } "}"
option     = ( "gap" | "min_duration" | "max_duration" | "margin" | "score" ) "=" expr
action     = "keep" | "drop" | show | "if" expr "{" { action } "}" { "else" "if" expr "{" { action } "}" } [ "else" "{" { action } "}" ]
show       = "show" NAME [ "at" expr ] [ "for" expr ] [ "{" { NAME "=" expr } "}" ]
film       = "film" "{" { "order" "=" ( "time" | "score" ) | "max_length" "=" expr | show } "}"      at most once
expr       = by strength: ||, &&, < <= > >= == != (also 1 < x < 5), |> NAME "(" [ expr { "," expr } ] ")", + -, * /, unary - !,
             ( expr ), literal, NAME, NAME "(" expr ")"
literal    = NUMBER [ "ms" | "s" | "min" | "h" ] | TEXT | "true" | "false"
type       = "i32" | "f32" | "Duration" | "String" | "bool"             a location can not be written in the file
```
**What is different from a programming language:**
- The order of the rules decides nothing, there is no "the later line wins". A name only has to be defined above its use, and only once.
- A `track` is not calculated once, it holds for every picture. `if` asks once per scene, never per picture. `keep` does not end anything.
- **Missing is not `false`.** `Motion` has no value for the first picture. A comparison with it is unknown and does not match, also after `!`, like `bool?` in C#. `else` applies whenever the condition is not true. `MovingAverage` and `Peak` ignore missing values.
- There are no loops, no own functions except filters, no lists and no imports.

## How it is evaluated
Steps 1 to 5 look at one video at a time. Filters are calculated once per video before that, over the whole video and not per scene.
1. **Match.** A picture is valid until the next one, also if this takes longer, for example in a recording of a screen on which nothing changes. The last one is valid until the end of the video.
2. **Find scenes.** Close interruptions up to `gap`, leave out what is shorter than `min_duration`, shorten to `max_duration`. This is the *core*, functions such as `highest` only look at it. Then add `margin` and join scenes of the same rule that touch (with `per` only for the same text). If a negative margin leaves nothing, the scene counts as too short.
3. **Decide.** Evaluate the block once per scene. Within one scene `drop` beats `keep`.
4. **Combine.** Kept scenes that touch or overlap become one *clip*, no matter from which rules. Then everything dropped is cut out. **Drop always wins**, exceptions belong in the condition: `when Track::Motion < 0.1 && !fight`. A clip can have several parts afterwards, but stays one unit.
5. **Apply cuts by hand.** They beat every rule.
6. **Choose.** With `max_length`, parts kept by hand come first, they are never shortened. Then clips are taken by the highest score of their scenes, for equal scores the earlier one. A clip that does not fit is **shortened to its best stretch**: the connected part where the `score` tracks are highest. So the moment with the most health bars stays. Without a score track it is the beginning. If long clips were always skipped, a slider that joins several fights could suddenly empty the film.
7. **Order** by `time` (videos as in the project, then time within the video) or `score`. The parts of a clip stay together.
8. **Place graphics**, because only now their time and `number` are known.

**No splinters.** Whenever steps 4 to 6 cut something off, the rest only stays if it still contains `min_duration` of a core, or 1 s if no `min_duration` is written.

**Graphics.** `at` is a time in the recording. If it was cut out, the graphic begins at the next visible moment of its scene, without one it is left out. `end - 3s` can therefore disappear when a clip is shortened. `for` is the time the viewer sees it. A graphic ends at the latest when the film leaves the scene, or when the next graphic of the same preset begins. It is left out with a note if less than half of its time would be visible, or if a value is missing, instead of showing "Welcome to ". Different presets can be visible at the same time, so they need different places in the picture. Rules supply data, the preset decides about font, place and animation.

**Graphics for strong moments.** A scene without `keep` changes nothing about the cut and only carries graphics. `attention` is the track from the first example:
```rust
track attention = count(Feature::Healthbar) |> Filter::MovingAverage(30s)

scene climax when attention >= 3 {
    min_duration = 2s
    show MotionGraphics::Intense                            // NEW: presets, visible as long as the attention is high
}
```
`if highest(attention) >= 3` in a scene chooses between graphics for the whole scene, and `strength = highest(attention)` passes the value on to the preset. A smoothed track already rises before the fight, a smaller window is more exact.

**Several videos.** Scenes never cross videos, but `max_length`, `score`, `order` and `number` apply to all videos together. A `per` scene with the same text as the one before it in the film does not show its graphics again. Ten recordings from Rome in a row get one title.

## Examples
**Game.** Works with today's data except `show`.
```rust
var("Attention at least") limit: f32 = 0.5 in 0.1..5
var("Smoothing") smoothing: Duration = 30s in 0s..60s
var("Longest film") length: Duration = 8min in 1min..30min

track enemies = count(Feature::Healthbar)
track attention = enemies |> Filter::MovingAverage(smoothing)

scene fight when attention >= limit {
    min_duration = 3s
    score = attention
    keep
    show MotionGraphics::FightTitle at start for 3s {       // NEW: presets
        title = "Fight {number}"
        enemies = highest(enemies)
    }
    if highest(enemies) >= 8 {
        show MotionGraphics::BigFight at start + 3s for 2s
    }
}

scene menu when Track::Motion < 0.1 && enemies == 0 {       // a still picture, a real menu detector would be better
    min_duration = 2s
    drop
}

film {
    max_length = length
    show MotionGraphics::Credits at end - 4s for 4s {       // NEW: presets
        title = "Lost Ark"
    }
}
```
Example: 4 health bars at 20-32 s (9 of them at 24-27 s), 3 at 33-41 s, 5 at 100-101 s, 6 at 200-210 s and 216-230 s, in between an open menu.

| Slider | In the film |
|---|---|
| as above | 8-51 s, 188-210 s, 216-240 s. The first two fights are one, the short flash at 100 s is gone, the menu is cut out |
| "Smoothing" 0 s | 20-32 s, 33-41 s, 200-210 s, 216-230 s, the exact fights |
| "Attention at least" 2 | 16-40 s, 195-210 s, 216-240 s |
| "Longest film" 1 min | 23-37 s, 188-210 s, 216-240 s. The better scene stays whole, of the first fight only the part around the 9 health bars |

**Vacation.** `calm` and `action` work with today's data. The title appears at the first moment of a place that is really in the film.
```rust
var("Calm up to") still: f32 = 0.5 in 0.1..3
var("Hectic from") hectic: f32 = 5 in 2..20

scene calm when Track::Motion <= still {
    gap = 0.5s                                              // a single shaky picture does not end the shot
    min_duration = 3s
    max_duration = 6s
    score = 1 - Track::Motion / still                       // 0 to 1, the calmer the better
    keep
}

scene action when hectic <= Track::Motion <= 30 {           // above that it is probably a cut or a covered lens
    gap = 1s
    min_duration = 1.5s
    max_duration = 8s
    margin = 0.5s
    score = (average(Track::Motion) - hectic) / (30 - hectic)
    keep
}

scene visit per Geo::City(Track::Location) {                // NEW: location and its names
    gap = 10min                                             // GPS is missing now and then
    show MotionGraphics::Place at start for 4s {            // NEW: presets
        name = first(Geo::City(Track::Location))
    }
}

film {
    max_length = 3min
}
```
`max_length` only looks at the score. It does not make sure that every place or a mixture of calm and hectic shots is in the film, see the open decisions.

**Essay.** Everything is kept, rules only take something away. It needs speech recognition to be useful. Until then `silent when Track::Motion <= 0.1` is a rough replacement for recordings of slides, not for a person who talks calmly. Chapters (NEW) would work like the place above, with `scene topic per Track::Chapter`.
```rust
var("Cut pauses from") silence: Duration = 0.6s in 0.5s..3s

scene recording when true {                                 // one scene per video
    min_duration = 0.5s                                     // no shorter rests between two pauses
    keep
}

scene silent when !Track::Speech {                          // NEW: speech
    min_duration = silence
    margin = -0.2s                                          // leaves a short breath on both sides
    drop
}

scene boring when Track::Motion < 0.2 {                     // neither keep nor drop: marks where another picture is needed
    min_duration = 20s
}

film {
    show MotionGraphics::Headline for 5s {                  // NEW: presets
        text = "Why games feel slow"
    }
}
```

## Settings in the UI
- A workflow is a rule file with its presets. Every project gets **its own copy**, so a slider never changes another project. "Save as workflow" writes it back.
- The text is the only place for the values. A slider replaces the number in `var(...) limit: f32 = 0.5`, everything else in the text stays as it is. A drag is one undo step, as `DocumentViewModel.Commit` already does it for other changes.
- The bar has one row per scene name, with kept, too short, dropped and no space in different colors, and the curve of the track (`attention`) with its limit as a line. The curve before and after a filter shows what "Smoothing" really does. While dragging, clips that disappear stay as an outline.
- Everything is evaluated again while dragging. One hour of video (18,000 pictures) took about 50 to 100 ms in the prototype.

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

public abstract record Value;                                      // only NumberValue, DurationValue, TextValue, ConditionValue, LocationValue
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

Example without a filter: a fight with the core 11-19 s, visible as 10-20 s, `min_duration` 3 s:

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
3:25  Unknown name 'Feature::Helthbar', did you mean 'Feature::Healthbar'?
6:20  min_duration needs a duration such as 2s, but this is a number
9:8   'attention' has a value for every picture, 'if' needs one for the scene, for example highest(attention) or average(attention)
12:9  'MotionGraphics::FightTitle' has no parameter 'titel', did you mean 'title'?
```
- All errors are collected with line and column. With an error nothing is evaluated: the last valid result stays visible in grey and the sliders are off. Only if a slider itself caused the error, for example `min_duration` above `max_duration`, they stay usable to move it back.
- Also errors: a missing `}`, a second `film`, a value outside of its range, a preset twice in one scene, a filter on something that is not a number for every picture.
- `max_length` and `order = score` need a `score` in every scene with `keep`. A division by zero is unknown, and an unknown score counts as the lowest, with a note. A rule that finds nothing is not an error, the UI shows "0 scenes".

A typo in `Track::` or `Feature::` can only be recognized if it is known what could exist. Therefore every `IVision` and `IMeasurement` states what it supplies, and `VideoAnalysis.Data` stores it as a list of `DataInfo(Name, Kind)`, even if nothing was found. Older analysis files do not contain the list, there only what was found is known. Still NEW: the kinds text, condition and location, and three separate cases: unknown name (error in the text), video analyzed without it (error for this video, "analyze again"), no value for this picture (normal).
**New data** is a `DataInfo` and a detector, the language does not change. Further **score tracks fit in today already**: every `IMeasurement` is a track of numbers, as `Motion` is. Texts, conditions and locations do not, `FrameInfo` needs typed values for them. `IVision` and `IMeasurement` only receive pictures, so speech and metadata need a new kind of detector whose result is added to the pictures. The project stores the **version** of the language, it only increases when old files would mean something else.

## What works today, what is missing
- **Exists:** health bars, motion and the core of the language, see the table at the top.
- **NEW, but today's data is enough:** the rest of the language and filters, clips as units, `max_length`, cuts by hand (director), rows, curve, sliders and several videos in a project (UI). With this, films can be cut from health bars and motion.
- **NEW, needed for every `show`:** presets with parameters in the UI. Until then every preset is unknown, so `show` is an error.
- **NEW data:** `DataInfo` and typed values per picture are small. The input for sound and metadata and the detectors for speech, chapters and places are probably the largest part.
- **Planned for later:** graphics that follow a track while they are visible, see below.
- **Left out on purpose:** positions of features, transitions, music, title cards with their own time (graphics always lie above a clip), relations between scenes ("after a fight"), a separate voice track with other pictures.

### Later: graphics that follow a track
Noted as an extension, not part of the build steps and not tried in the prototype. Today a graphic gets fixed values when it starts. A bar that rises and falls with the attention needs the track itself:
```
show MotionGraphics::AttentionBar {
    level = live(attention)
}
```
- `live(...)` takes a track of numbers and is only possible for parameters of `show`. Without it a track stays an error there, so nobody gets a moving value by accident.
- The preset has to state which parameters can move. `Argument` then holds either a `Value` or a curve of times in the film and numbers.
- The curve follows the cut: at every moment it has the value of the picture that is visible. It jumps where something was cut out, the preset can soften that.
- Open: how values between two analyzed pictures (0.2 s apart) are filled, probably linear, and what a missing value shows. In `film` it is only possible if the curve goes across all clips.
- Most of the work is in the presets, whose parameters have to follow a curve similar to keyframes.

### Later: `join` instead of `gap`
Noted as an extension, not decided and not tried in the prototype. A condition instead of a fixed length says when two pieces belong to the same scene, so the recording date can be used:
```
join when pause <= 3h && same(Date::Day(Track::Recorded))
```
- `pause` is the real time between the two pieces, `same(...)` compares a value before and after it. Within one video `join when pause <= 2s` is the same as `gap = 2s`.
- A scene could then go across several videos, today it always ends with its video. Cuts would still belong to one video each.
- Open: videos without a date, wrong dates and clocks that differ between cameras (correct them per video in the UI), time zones, time lapse and slow motion.

## Own language or an existing one
| | Own language | IronPython, Python.NET |
|---|---|---|
| Work | About 1,200 to 1,500 lines plus tests (the prototype has about 900 dense ones), ours to maintain | A package and a binding, Python.NET also needs a CPython |
| Power, documentation, editors | Small on purpose, only what we write | Everything, IronPython at language level 3.4 |
| Typos, types, sliders, needed detectors | Known from the text, before evaluation | Only by running it with conventions, or with a check of our own on top |
| C# side, files from others | Defined classes, a file can only make a bad film | `dynamic` or conversions, a file can run any code |

**Recommendation: own language.** The UI has to understand a file without running it. The limit against growth: what a rule can not express becomes a measurement or a filter in C#, not a new language feature. If rules regularly need loops, this decision was wrong, but result, cuts and UI could be used with another language as well. Python fits better in front of the director, for example for speech recognition.

## Build steps
Lexer and recursive parser by hand, no package. The syntax tree consists of records with line and column. A binder checks names, types and levels and creates typed functions such as `NumberExpression<Picture>` or `NumberExpression<SceneContext>`, so C# prevents mixing up the levels as well. Filters implement `ITrackFilter`.
1. **Done:** `VideoAnalysis` contains what was searched for (`DataInfo`), and a picture is valid until the next one. Before, still shots at 23.976, 24 and 29.97 fps broke into single pictures. Not done: `Motion` depends on the interval, so videos with different intervals need a warning.
2. **Done, except** `let`, `drop`, `if` and the other filters: `var`, `track`, `MovingAverage`, `scene ... when` with options, `keep` and errors. `AnalyzerSample` takes a rule file. This replaced `IScoreing` with its two classes. Measurements are `float`, numbers in the text have to be compared so that `Track::Motion <= 0.1` also finds exactly 0.1.
3. Own filters, `film`, `score` and cuts by hand, with a test for every row of the table of cuts (the cuts of all rows already work in the prototype, marking new parts was not tried). Now it is clear whether the language is worth it, before the UI depends on it.
4. Rows, curve and sliders in the UI, clip parts as `Video` layers. Every layer opens its file itself today, many clips need to share it.
5. Presets with parameters and `show`, afterwards new data and `per`.

## Open decisions
| Question | Recommendation |
|---|---|
| An own language, although it has to be maintained and has no loops? | Yes |
| Does `drop` always win, or the later rule as in a script? | `drop`, so the order of the rules never matters |
| Is `\|>` for filters fine, or rather `attention.moving_average(30s)`? | `\|>`, it reads like a pipeline and keeps `Filter::Name` |
| Slider values in the text or beside it? Beside it allows "reset" and one workflow for several projects, but a default changed in the text then has no effect while a stored value exists | In the text, with a copy per project |
| Does a trimmed clip stay if no rule finds it anymore? After many trims a slider has little effect | Yes, with a visible pin and "Back to the rules" |
| New parts next to a cut by hand: show or hide? | Show and mark them |
| A clip is too long for `max_length`: shorten or leave out? | Shorten to the best stretch by its score track. Only clips kept by hand may exceed the length |
| Texts like `"Fight {number}"` in the rules, or only in the preset? | In the rules, but only names. Numbers can also be passed on their own |
| Should `max_length` spread the film over places, videos or kinds of scenes? Today it only looks at the score | Later, first see with real videos what is missing |
| Do several videos compete for one length, or does each get a share? | Compete, a share later if one video takes everything |
| Which data comes next, speech (essay) or places (vacation)? | Speech, the essay is hardly useful without it |
