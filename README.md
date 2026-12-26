# Skmr.Editor

## Engine

The engine is the part that manages file input and output. It contains datastructures to read files and decodes H.264, H.265, VP8 and VP9 with the codecs in Rust of the folder [Codex](src/Codex/README.md). Videos are encoded as AV1 with rav1e.

This will also be extendet for simple tasks to adjust the images like intrapolation for scaling images more effective.

## Data

## Analyzer

The analyzer should be used to gain further information from the imagedata itself. Tasks are to alter images to detect certain parts of images. For this tasks EMGU CV is used.

It is divided into the namespaces `Video` for pictures and videos, `Audio` for the sound of videos and recordings, and `Text` for scripts, which are divided into headings, passages and files.

The second part of the analyzer is machine learning. We inted to use Keras to create modles that are trained. This should help to categorize clips more effective into categories like games. Also it would allow us to detect certain objects inside a image.

The goal is to automate decisionmaking for cutting videos.

The structure already exists, most of the detection logic will follow later:

| Step | Part | Extend it with |
|---|---|---|
| Supply the pictures of a video as RGB | `VideoScanner` of the engine | `IFrameProcessor`, everything that wants to receive the pictures |
| Collect what is visible in the pictures | `FeatureExtractor` | `IVision` for things at a position (health bars), `IMeasurement` for the whole picture (motion) |
| Describe the sound | `SoundExtractor` | `ISoundMeasurement` for the sound of every picture (loudness) |
| Know what exists | `Analyzers`, a list with names and descriptions | an entry for every new analyzer |
| Choose what is used | `AnalysisProfile`, a folder can remember one | |
| Run all of them for a video | `VideoAnalyzer` | |
| Keep the result | `VideoAnalysis`, can be saved as JSON | |

The analyzer only describes what is in a video. What happens with it is decided by the director.

## Director

The director decides how a video is put together. It only knows the result of the analyzer (`VideoAnalysis`, part of `Skmr.Editor.Data`), but neither the analyzer itself, the engine nor the video. Its settings can therefore be changed as often as needed without analyzing the video again.

| Step | Part | Extend it with |
|---|---|---|
| Describe which parts are interesting | `RuleFile`, a small [rule language](src/Skmr.Editor.Director/RULES.md) | rule files, `ITrackFilter` for new filters |

`samples/AnalyzerSample` shows how both work together.

## App

The graphical editor: files, motion graphics, voice recording, director, cutting and video export. More about it in its [README](src/Skmr.Editor.App/README.md). Its generic parts, such as the timeline, are in [Skmr.Editor.UI.Components](src/Skmr.Editor.UI.Components/README.md). Everything about files, their analysis and notes that does not need a project is in [Skmr.Editor.Material](src/Skmr.Editor.Material/README.md), so that other programs can use it too. [Skmr.Editor.Material.App](src/Skmr.Editor.Material.App/README.md) is such a program: a library for recordings that measures them and keeps your notes.

## Images

Images are Functions that can be used to alter images aswell as generate new images.

## Samples
```csharp
public void EncodingWithRav1e()
{
    var outp = File.Open("out_file.ivf", FileMode.Create);

    IVideoEncoder rav1e = new Rav1e(width, height);
    Image<RGB>? frame = null;

    //Read Frames
    foreach(Image<RGB>? frame in getFrames())
    {
        //Encode Frames
        rav1e.SendFrame(frame);

        //Get Finished Frames
        var status = rav1e.ReceiveFrame(out byte[]? data);

        //If a frame is ready, write it to the file
        if (status == EncoderState.Success && data != null)
        {
            outp.Write(data, 0, data.Length);
        }
    }

    //No more new Frames
    rav1e.Flush();

    //Get Remaining Frames
    while (true)
    {
        var status = rav1e.ReceiveFrame(out byte[]? data);

        if (status == EncoderState.Ended) break;
        if (status == EncoderState.Success && data != null)
        {
            outp.Write(data, 0, data.Length);
        }
    }
}
```
  
