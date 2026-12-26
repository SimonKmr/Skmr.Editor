using Avalonia.Threading;
using Skmr.Editor.Analyzer.Audio;
using Skmr.Editor.App.Cameras;
using Skmr.Editor.App.Files;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.Sound;
using Skmr.Editor.Engine.Audio;
using Skmr.Editor.Material.Files;
using Skmr.Editor.Material.Sound;
using Skmr.Editor.Material.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.App.ViewModels
{
    public enum PassageState { Open, Recorded, TextChanged }

    /// <param name="Section">The heading above it, empty if there is none</param>
    /// <param name="Recording">null if it was not recorded yet</param>
    public record Passage(PassageItem Item, string Section, Recording? Recording)
    {
        public int Number => Item.Number;
        public string Text => Item.Text;
        public Take? Take => Recording?.Used;

        public PassageState State => Take is null ? PassageState.Open : RecordingMatcher.IsSameText(Take.Text, Text) ? PassageState.Recorded : PassageState.TextChanged;
    }

    /// <summary>
    /// Records the script of the project passage by passage. Every take is a file in a folder next to the project, which is never deleted.
    /// </summary>
    public class SoundboothViewModel
    {
        // Without samples the microphone does not work anymore
        private static readonly TimeSpan maximumSilence = TimeSpan.FromSeconds(3);

        // Of the name of a file
        private const int MaximumNameLength = 40;

        private readonly DocumentViewModel document;
        private readonly ScriptBlocksViewModel blocks;
        private readonly MediaViewModel media;
        private readonly IMicrophones microphones;
        private readonly SoundPlayer player = new();
        private readonly Stopwatch playTime = new();
        private readonly DispatcherTimer recordTimer;
        private readonly DispatcherTimer playTimer;
        private TakeRecorder? recorder;
        private IDisposable? microphone;
        private Passage? recorded;
        private int selected;
        private int scriptRequest;
        private bool isActive;
        private bool isReaderVisible;
        private string? error;

        private Project Project => document.Project;

        /// <summary>All passages of the script of the project</summary>
        public IReadOnlyList<Passage> Passages { get; private set; } = [];
        public Passage? Selected => Passages.ElementAtOrDefault(selected);
        public Passage? Next => Passages.ElementAtOrDefault(selected + 1);

        /// <summary>null for the default one of Windows</summary>
        public string? Microphone { get; private set; }
        public IReadOnlyList<string> Microphones { get; private set; } = [];

        public WebcamViewModel Webcam { get; }

        /// <summary>The selected passage is being recorded</summary>
        public bool IsRecording => recorder is not null;

        /// <summary>The microphone needs a moment, what is said before that is lost</summary>
        public bool IsStarting => IsRecording && RecordedLength == TimeSpan.Zero;

        /// <summary>The next take is recorded into a folder next to the project, therefore the project has to be saved before</summary>
        public bool NeedsFile => document.FilePath is null;

        public TimeSpan RecordedLength => recorder?.Length ?? TimeSpan.Zero;

        /// <summary>The take that is played, null if none is</summary>
        public Take? Playing { get; private set; }

        /// <summary>In the file of the played take, in seconds</summary>
        public double PlayPosition { get; private set; }

        /// <summary>Why something does not work, null without problems</summary>
        public string? Error => error ?? microphones.Problem ?? player.Error;

        /// <summary>Passages, takes, the selection or what is happening now changed</summary>
        public event Action? Changed;

        /// <summary>More was recorded or played, or a take was trimmed</summary>
        public event Action? Progressed;

        public SoundboothViewModel(DocumentViewModel document, ScriptBlocksViewModel blocks, MediaViewModel media, IMicrophones microphones, ICameras cameras)
        {
            Webcam = new(cameras);
            (this.document, this.blocks, this.media, this.microphones) = (document, blocks, media, microphones);
            recordTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Input, (_, _) => CheckRecording());
            recordTimer.Stop();
            playTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) => AdvancePlaying());
            playTimer.Stop();
            player.ErrorChanged += () => Changed?.Invoke();
            document.Opened += () =>
            {
                // It belonged to the old project
                if (IsRecording) CloseRecorder();
                StopPlaying();
                (selected, error) = (0, null);
                player.ClearError();
            };
            document.Restored += _ => StopPlaying();
            document.Changed += change =>
            {
                // The other areas change the project very often
                if (isActive && change.HasFlag(Change.Structure)) Refresh();
            };
            media.Changed += () =>
            {
                if (isActive) Progressed?.Invoke();
            };
        }

        /// <summary>Whether the panel with the text to read is visible, only there the webcam can be seen. Closing it completes the recording.</summary>
        public bool IsReaderVisible
        {
            get => isReaderVisible;
            set
            {
                if (value == isReaderVisible) return;
                Stop();
                isReaderVisible = value;
                if (value) RefreshMicrophones();
                Webcam.IsActive = isActive && isReaderVisible;
            }
        }

        /// <summary>Whether any panel of the soundbooth is visible</summary>
        public bool IsActive
        {
            get => isActive;
            set
            {
                if (value == isActive) return;
                Stop();
                isActive = value;
                Webcam.IsActive = isActive && isReaderVisible;
                if (!value) return;
                media.Retry();
                RefreshMicrophones();
                Refresh();
            }
        }

        private void Refresh()
        {
            var old = Selected;
            var items = new List<(PassageItem Item, string Section)>();
            var section = "";
            foreach (var item in blocks.GetProjectItems())
            {
                if (item is HeadingItem heading) section = heading.Text;
                else if (item is PassageItem passage) items.Add((passage, section));
            }
            var recordings = RecordingMatcher.Match([.. items.Select(x => x.Item.Text)], Project.Recordings);
            Passages = [.. items.Select((x, i) => new Passage(x.Item, x.Section, recordings[i]))];

            // The same passage stays selected if other ones were added before it
            var same = old is null ? null : Passages.Where(x => x.Text == old.Text).MinBy(x => Math.Abs(x.Number - old.Number));
            selected = same is not null ? same.Number - 1 : Math.Clamp(selected, 0, Math.Max(0, Passages.Count - 1));
            Changed?.Invoke();
        }

        private void SetError(string? value)
        {
            error = value;
            player.ClearError();
            Changed?.Invoke();
        }

        public void Select(Passage passage)
        {
            if (IsRecording || passage.Number > Passages.Count) return;
            StopPlaying();
            selected = passage.Number - 1;
            SetError(null);
        }

        /// <param name="offset">1 for the next one, -1 for the previous one</param>
        public void SelectOther(int offset)
        {
            if (Passages.ElementAtOrDefault(selected + offset) is Passage passage) Select(passage);
        }

        /// <summary>Records another script. The takes of the old one stay in the project, they appear again as soon as it is used again.</summary>
        public async Task UseScript(SourceFile script)
        {
            if (IsRecording) return;
            var isOther = script.Path != Project.ScriptPath;
            var request = ++scriptRequest;
            // Another script can be chosen or a take begin while a slow file is read
            bool IsCurrent() => request == scriptRequest && !IsRecording;
            var problem = await blocks.Use(script, IsCurrent);
            if (!IsCurrent()) return;
            if (problem is null && isOther && Passages.Count > 0) Select(Passages[0]);
            else if (problem is not null) SetError(problem);
        }

        /// <summary>What is known about the file of a take</summary>
        public MediaFile GetFile(Take take) => media.Get(take.Path);

        #region Microphone

        public void RefreshMicrophones()
        {
            var names = microphones.GetNames();
            // It stays selected if it is not connected at the moment, otherwise another one would be used without being noticed
            Microphones = Microphone is null || names.Contains(Microphone) ? names : [.. names, Microphone];
        }

        /// <param name="name">null for the default one</param>
        public void SelectMicrophone(string? name) => Microphone = name;

        #endregion

        #region Recording

        /// <summary>The loudest sample of every part of the current take, see <see cref="Waveform.PartsPerSecond"/></summary>
        public IReadOnlyList<float> GetLevels() => recorder?.GetLevels() ?? [];

        /// <summary>Records another take of the selected passage. The project has to be saved before, see <see cref="NeedsFile"/>.</summary>
        public async void Record()
        {
            if (IsRecording || NeedsFile || Selected is not Passage passage) return;
            StopPlaying();
            SetError(null);
            if (microphones.Problem is not null) return;

            TakeRecorder current;
            try
            {
                current = new TakeRecorder(CreatePath(passage));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                SetError(e.Message);
                return;
            }
            (recorder, recorded) = (current, passage);
            Webcam.Begin(GetVideoPath(current.Path), () => current.Position);
            Changed?.Invoke();

            IDisposable opened;
            try
            {
                // Can take a second for wireless ones
                opened = await Task.Run(() => microphones.Open(Microphone, TakeRecorder.SampleRate, current.Receive));
            }
            catch (Win32Exception e)
            {
                if (recorder != current) return;
                CloseRecorder();
                SetError(e.Message);
                return;
            }
            // It was already stopped
            if (recorder != current)
            {
                opened.Dispose();
                return;
            }
            microphone = opened;
            current.Begin();
            recordTimer.Start();
        }

        /// <summary>Begins the current take again, what was recorded until now is lost.</summary>
        public void Restart()
        {
            if (recorder is not TakeRecorder current) return;
            Webcam.Cancel();
            current.Restart();
            Webcam.Begin(GetVideoPath(current.Path), () => current.Position);
            Progressed?.Invoke();
        }

        /// <summary>Completes the current take and goes on with the next passage, or stops after the last one.</summary>
        public void Continue()
        {
            // Nothing was said yet
            if (!IsRecording || IsStarting) return;
            if (Next is not Passage next)
            {
                Stop();
                return;
            }
            var passage = recorded!;
            RecordedTake take;
            try
            {
                take = recorder!.Continue(CreatePath(next));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Stop();
                SetError(e.Message);
                return;
            }
            recorded = next;
            var current = recorder;
            var video = Webcam.Continue(take.Length, GetVideoPath(current.Path), () => current.Position);
            Keep(passage, take, video);
            // The new recording can not change the order of the passages
            selected = next.Number - 1;
            Changed?.Invoke();
        }

        /// <summary>Stops recording, which keeps the take, or playing.</summary>
        public void Stop()
        {
            StopPlaying();
            if (IsRecording) StopRecording();
        }

        private void StopRecording(string? problem = null)
        {
            var passage = recorded!;
            var (take, video) = CloseRecorder();
            Keep(passage, take, video);
            if (problem is not null) SetError(problem);
            Changed?.Invoke();
        }

        private (RecordedTake Take, RecordedVideo? Video) CloseRecorder()
        {
            recordTimer.Stop();
            microphone?.Dispose();
            var result = recorder!.Complete();
            var video = Webcam.Complete(result.Length);
            (microphone, recorder, recorded) = (null, null, null);
            if (result.Length == TimeSpan.Zero) TryDelete(result.Path);
            return (result, video);
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // An empty file, which is not used
            }
        }

        private void CheckRecording()
        {
            if (recorder!.Error is string problem) StopRecording(problem);
            else if (recorder.Silence > maximumSilence) StopRecording("The microphone does not work anymore");
            else Progressed?.Invoke();
        }

        /// <summary>Adds a take to the project and uses it, as a single step.</summary>
        private void Keep(Passage passage, RecordedTake recordedTake, RecordedVideo? video)
        {
            if (recordedTake.Length == TimeSpan.Zero) return;
            document.Commit();

            var recording = GetRecording(passage);
            if (recording is null) Project.Recordings.Add(recording = new Recording { Script = Project.ScriptPath });
            recording.Passage = passage.Number;

            var take = new Take(recordedTake.Path, GetNextNumber(recording), passage.Text, recordedTake.Length.TotalSeconds) { Video = video?.Path };
            var (start, end) = SpeechAnalyzer.FindSpeech(recordedTake.Levels, TakeRecorder.LevelsPerSecond);
            // The last part can be shorter than the others
            if (recordedTake.Levels.Count > 0) take.Trim(start / (double)TakeRecorder.LevelsPerSecond, end == recordedTake.Levels.Count ? take.Length : end / (double)TakeRecorder.LevelsPerSecond);
            recording.Takes.Add(take);
            recording.Used = take;
            document.Commit();
            document.Notify(Change.Structure);
            if (!isActive) Refresh();

            if (recordedTake.Error is not null) SetError(recordedTake.Error);
            // The sound is more important
            else if (video?.Error is not null) SetError("The video of the webcam is not complete: " + video.Error);
            else if (recordedTake.Levels.All(x => x == 0)) SetError("Only silence was recorded. Is the right microphone selected, and is it switched on?");
        }

        /// <returns>The recording that gets the next take of the passage, null for a new one</returns>
        private Recording? GetRecording(Passage passage)
        {
            if (passage.Recording is not Recording recording || !Project.Recordings.Contains(recording)) return null;
            // A similar passage of another script keeps its own takes
            return recording.Script == Project.ScriptPath || recording.Takes.Any(x => RecordingMatcher.IsSameText(x.Text, passage.Text)) ? recording : null;
        }

        private static int GetNextNumber(Recording? recording) => recording is null ? 1 : recording.Takes.Max(x => (int?)x.Number) + 1 ?? 1;

        /// <summary>The number that the take gets which is recorded now or next</summary>
        public int NextTake => GetNextNumber(Selected is null ? null : GetRecording(Selected));

        // The names are only for people, they do not change with the script
        private string CreatePath(Passage passage)
        {
            var projectPath = document.FilePath!;
            var folder = Path.Combine(Path.GetDirectoryName(projectPath)!, Path.GetFileNameWithoutExtension(projectPath) + " recordings");
            Directory.CreateDirectory(folder);

            var words = new string(passage.Text.Select(x => char.IsLetterOrDigit(x) ? x : char.IsWhiteSpace(x) ? ' ' : '\0').Where(x => x != '\0').ToArray());
            var name = GetStart(words, MaximumNameLength).Trim();
            name = name.Length > 0 ? $"{passage.Number:00} {name}" : $"{passage.Number:00}";
            for (int number = GetNextNumber(GetRecording(passage)); ; number++)
            {
                // Takes that were undone still have their file
                var path = Path.Combine(folder, $"{name}, take {number}.wav");
                if (!File.Exists(path) && !File.Exists(GetVideoPath(path))) return path;
            }
        }

        private static string GetVideoPath(string path) => Path.ChangeExtension(path, ".mkv");

        /// <returns>The first words of a text</returns>
        private static string GetStart(string text, int length)
        {
            text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length <= length) return text;
            var end = text.LastIndexOf(' ', length);
            // Not between the two halves of a character
            if (end <= 0) end = char.IsHighSurrogate(text[length - 1]) ? length - 1 : length;
            return text[..end];
        }

        #endregion

        #region Takes

        public void Use(Take take)
        {
            if (IsRecording || Selected?.Recording is not Recording recording || !recording.Takes.Contains(take)) return;
            StopPlaying();
            recording.Used = take;
            Complete();
        }

        /// <summary>Its file is not deleted.</summary>
        public void Remove(Take take)
        {
            if (IsRecording || Selected?.Recording is not Recording recording || !recording.Takes.Remove(take)) return;
            StopPlaying();
            if (recording.Used == take) recording.Used = recording.Takes.LastOrDefault();
            if (recording.Used is null) Project.Recordings.Remove(recording);
            Complete();
        }

        /// <summary>Changes the used part of a take, <see cref="CompleteTrim"/> has to follow.</summary>
        /// <param name="position">In seconds</param>
        public void Trim(Take take, bool isStart, double position)
        {
            if (Playing == take) StopPlaying();
            if (isStart) take.Trim(position, take.End);
            else take.Trim(take.Start, position, isStart: false);
            Progressed?.Invoke();
        }

        public void CompleteTrim() => Complete();

        private void Complete()
        {
            document.Commit();
            document.Notify(Change.Structure);
        }

        public void TogglePlaying(Take take)
        {
            if (IsRecording) return;
            var wasPlaying = Playing == take;
            StopPlaying();
            if (wasPlaying) return;

            Playing = take;
            PlayPosition = take.Start;
            static long ToSamples(double seconds) => (long)(seconds * AudioMixer.SampleRate);
            player.Start([new AudioClip(take.Path) { SourceStart = ToSamples(take.Start), Length = ToSamples(take.UsedLength) }], 0, null);
            playTime.Restart();
            playTimer.Start();
            Changed?.Invoke();
        }

        /// <summary>Stops the take, but no recording.</summary>
        public void StopPlaying()
        {
            if (Playing is null) return;
            playTimer.Stop();
            player.Stop();
            Playing = null;
            Changed?.Invoke();
        }

        private void AdvancePlaying()
        {
            if (player.IsStarting)
            {
                playTime.Restart();
                return;
            }
            // Without a device the time still runs
            PlayPosition = Playing!.Start + (player.Position ?? playTime.Elapsed).TotalSeconds;
            if (PlayPosition >= Playing.End) StopPlaying();
            else Progressed?.Invoke();
        }

        #endregion
    }
}
