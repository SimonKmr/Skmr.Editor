# Rules for the director

A rule file describes which parts of a video are interesting. The director reads it together with the result of the analyzer (`VideoAnalysis`) and returns scenes. Changing a value only evaluates the rules again, the video is not analyzed again. Plans for later are in [RULES-IDEAS.md](RULES-IDEAS.md).

```rust
var limit: f32 = 0.5 {
    label = "Attention at least"
    range = 0.1..5
}

var smoothing: Duration = 30s {
    label = "Smoothing"
    range = 0s..60s
}

track attention = count(Feature::Healthbar)
    |> Filter::MovingAverage(smoothing)
    |> Filter::AtLeast(limit)
    |> Filter::MinDuration(3s)

track moving = Track::Motion >= 0.1
    |> Filter::Margin(1s)

scene fight = attention * moving {
}
```
1. A **var** is a value that can be changed in a UI.
2. A **track** has one value for every picture. **Filters** are only used here.
3. A **scene** combines tracks by calculating. **All pictures with a value above 0 belong to it** unless it says something else, connected pictures become one scene.
4. The **film** decides which scenes stay if there are too many.

## Variables
`var name: type = value`. The block describes how it is shown in a UI, all of it can be left out: without `label` the name is shown, without `range` there are no limits. The range includes both ends.

| Type | Value | Range | In a UI |
|---|---|---|---|
| `i32` | `3` | `1..10` | Slider with whole steps |
| `f32` | `0.5` | `0.1..5` | Slider |
| `Duration` | `30s`, units `ms`, `s`, `min`, `h` | `0s..1min` | Slider |
| `bool` | `true` | none | Check box |

## Tracks
| Data of the analyzer | Meaning |
|---|---|
| `Track::Motion` | Difference to the previous picture in percent. Every `IMeasurement` is a track |
| `Track::Loudness` | How loud the sound is in decibels, from 0 for silence to 60 for the maximum. Every `ISoundMeasurement` is a track |
| `Track::Loudness_2` | The same for the second sound of the video, for example the microphone, and so on. `Track::Loudness` is always the first one. The number stays the same when a sound gets another name. Videos without this sound have no value |
| `count(Feature::Healthbar)` | How many of them are visible. Every `IVision` states which features it finds |

### Notes
What the user wrote down about a video in the area Files are tracks as well. Like all others they need an analysis of the video. They are 1 or 0:

| Name | 1 for |
|---|---|
| `Tag::dog` | All pictures of the videos with this tag |
| `Marker::bark` | The picture at every marker with this name |
| `Segment::shaky` | All pictures of every segment with this name |

```rust
track good = 1 - Segment::shaky
track bark = Marker::bark
    |> Filter::Margin(2s)

scene usable = good * (1 + Tag::dog + 3 * bark)
```
Everything in a name that is not a letter or digit becomes `_`, such as `Marker::look_at_camera`. A name that begins with a digit gets another `_` in front of it. Upper and lower case are the same. If no video has the name, it is 0 everywhere. This is only a warning (`Warnings`), so that rules still work in other projects and after something was deleted.

### Filters
Names with `::` come from the program, all others from the file, so they never collide.

| Filter | Result |
|---|---|
| `Filter::MovingAverage(30s)` | Average of 15 s before and 15 s after. Closes gaps, removes short flashes, and moments with high values last longer |
| `Filter::AtLeast(0.5)` | Lower values become 0 |
| `Filter::MinDuration(3s)` | Parts above 0 that are shorter become 0 |
| `Filter::Margin(1s)` | Makes parts above 0 longer on both sides, with the value from their edge. Also closes gaps up to twice the length |

`|>` applies to everything to its left, filters are used from left to right. Their order matters: `MinDuration` before `Margin` measures without the margin. `MovingAverage` never sets anything to exactly 0 around a moment, so it is usually followed by `AtLeast`.

The moving average is the `Score.Smooth(15)` of the old director. It divided by 15 instead of 30, so its limit of 1 is 0.5 here.

A new filter is a class that implements `ITrackFilter` and is registered in `Binder`, together with an example and a description for the editor.

## Scenes
| Operation | Meaning for tracks that are never negative |
|---|---|
| `a + b` | One of them is enough |
| `a * b` | Both are needed |
| `a - b` | `a`, but only where it is higher than `b` |
| `0.6 * a + 0.4 * b - 0.5` | Weighted, together they have to be above 0.5 |

To exclude something completely, multiply with a condition: `attention * (Track::Motion >= 0.1)`. When calculating, `true` is 1 and `false` is 0.

The block in `{ }` can be left out. With `visible` it decides itself which pictures belong to the scene, instead of all above 0:
```rust
scene fight = 0.6 * attention + 0.4 * Track::Motion {
    visible = Scene::Value > 1.5
}
```
`Scene::Value` is the value of the scene and only known in its block. `visible` can be any condition, also with other tracks: `Scene::Value > limit && moving > 0`. It is asked for every picture, so there is no minimum duration afterwards. Later the block will also contain what happens with the scene, such as showing motion graphics.

## Film
```rust
film {
    max_length = 8min
}
```
Without `film`, or without `max_length`, all scenes are in the film. With it, the scenes with the highest score are taken until the film is full:
- **The score of a scene** is the average of its value. All scenes share one scale, so a factor makes one kind more important: `scene boss_fight = 5 * boss * moving`.
- **Scenes are never shortened.** One that does not fit is left out and the next one is tried. The film is therefore usually a little shorter than allowed, and a scene that is longer than the film is never in it.
- The film stays in the order of the video. Where scenes overlap, the time only counts once.

`max_length` can be calculated from variables. `film` can be anywhere in the file, but only once.

## Calculating
By strength, from the weakest: `||`, `&&`, `< <= > >= == !=`, `+ -`, `* /`, `- !` in front of a value, `( )`.
- An `i32` can be used wherever an `f32` is needed. A division always results in an `f32`, so `1 / 2` is not 0.
- `Duration` and numbers are not mixed: `1s + 2` is an error, `1s * 2` and `4s / 2s` are not.
- Some values are unknown, for example the motion of the first picture or a division by zero. What is calculated with them is unknown as well, and they never belong to a scene.
- Names have to be defined above their use and only once. The order of the scenes has no influence.

## Errors
All errors are collected with line and column, similar names are suggested. With an error nothing is evaluated.
```
11:25  Unknown feature 'Feature::Helthbar', did you mean 'Feature::Healthbar'?
19:34  Filters belong to a track, a scene only combines tracks
```
Analysis files from before the rules do not contain what was searched for. A feature that was not found there is an unknown name, analyze the video again in this case.

## Grammar
```
file     = { var | track | scene | film }          one statement per line, // starts a comment
var      = "var" NAME ":" type "=" value [ "{" { "label" "=" TEXT | "range" "=" value ".." value } "}" ]
type     = "i32" | "f32" | "bool" | "Duration"
track    = "track" NAME "=" expr { "|>" NAME "(" expr ")" }      |> can also start the next line
scene    = "scene" NAME "=" expr [ "{" [ "visible" "=" expr ] "}" ]
film     = "film" "{" [ "max_length" "=" expr ] "}"                at most once
expr     = the operators above, value, NAME, "count" "(" NAME ")"
value    = [ "-" ] NUMBER [ "ms" | "s" | "min" | "h" ] | "true" | "false"
```

## In C#
```csharp
analysis = analysis with { Notes = FileNotes.Load(videoPath) };                  // optional
var rules = RuleFile.Parse(text, [.. analysis.Data, .. analysis.Notes.GetData()]);    // Problems, Warnings, Variables
rules = rules.Change("limit", "0.8");                // the same text with another value
var result = rules.Direct(analysis);                 // Scenes with their score, Clips without overlaps, and the values of all Tracks
var next = rules.Complete(line, column);             // what can be written there, also with problems
```
For an editor, a `Problem` has the length of the wrong word and what was probably meant, `Definitions` contains the lines of all statements, and `Limits` the variables with which a track is compared. `CreateExplainer` shows for a single picture how a scene or track gets its value: every statement with the values of its names, what the filters changed and why, and what was measured.

`samples/AnalyzerSample` uses it with the rule files in its folder `Rules`.
