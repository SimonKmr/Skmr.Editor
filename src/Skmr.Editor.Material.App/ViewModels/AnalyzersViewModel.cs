using Skmr.Editor.Analyzer;
using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Material.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Skmr.Editor.Material.App.ViewModels
{
    /// <summary>What the analyzers do, which of them the current profile uses, and what one of them finds in the picture at the playhead</summary>
    public class AnalyzersViewModel
    {
        private readonly ProfilesViewModel profiles;
        private readonly VideosViewModel videos;
        private bool isActive, isRunning, isOutdated;
        // Of the video in which something was searched last. It is a new one after the video was loaded again
        private VideoInfo? triedInfo;

        public AnalyzerInfo Selected { get; private set; } = Analyzers.All[0];

        /// <summary>What <see cref="Selected"/> finds, null as long as it is not known</summary>
        public FrameInfo? Result { get; private set; }

        /// <summary>Why there is no result, null without problems</summary>
        public string? Error { get; private set; }

        public event Action? SelectionChanged;
        public event Action? ResultChanged;

        public AnalyzersViewModel(ProfilesViewModel profiles, VideosViewModel videos)
        {
            (this.profiles, this.videos) = (profiles, videos);
            videos.SelectionChanged += Reset;
            videos.PositionChanged += () => _ = Try();
            videos.VideoChanged += video =>
            {
                if (video == videos.Selected && !ReferenceEquals(video.Info, triedInfo)) _ = Try();
            };
        }

        /// <summary>The analyzers only run while their result is visible.</summary>
        public void SetActive(bool isActive)
        {
            if (this.isActive == isActive) return;
            this.isActive = isActive;
            if (isActive) _ = Try();
        }

        public void Select(AnalyzerInfo analyzer)
        {
            if (analyzer == Selected) return;
            Selected = analyzer;
            SelectionChanged?.Invoke();
            Reset();
        }

        private void Reset()
        {
            (Result, Error) = (null, null);
            ResultChanged?.Invoke();
            _ = Try();
        }

        // Moving the playhead is faster than most analyzers, only the last position matters then
        private async Task Try()
        {
            isOutdated = true;
            if (isRunning || !isActive) return;
            isRunning = true;
            while (isOutdated && isActive)
            {
                isOutdated = false;
                if (videos.Selected is not { Info: not null, Error: null } video || !Selected.IsAvailable) break;
                var (analyzer, time) = (Selected, video.Time);
                triedInfo = video.Info;
                var (result, error) = await Task.Run<(FrameInfo?, string?)>(() =>
                {
                    try
                    {
                        return (VideoAnalyzer.Try(video.Path, analyzer, time), null);
                    }
                    catch (Exception e)
                    {
                        // Missing libraries are only the inner reason
                        return (null, e.GetBaseException().Message);
                    }
                });
                if (analyzer != Selected || video != videos.Selected) continue;
                (Result, Error) = (result, error);
                ResultChanged?.Invoke();
            }
            isRunning = false;
        }

        #region Profile

        /// <summary>A folder is chosen and its profile can be read</summary>
        public bool HasProfile => profiles.Opened is not null;

        public bool IsUsed(AnalyzerInfo analyzer) => profiles.Opened?.GetAnalyzers().Contains(analyzer) == true;

        /// <summary>A profile always has at least one analyzer.</summary>
        public bool CanToggle(AnalyzerInfo analyzer) => profiles.Opened is { } profile && analyzer.IsAvailable && (!IsUsed(analyzer) || profile.GetAnalyzers().Skip(1).Any());

        /// <summary>The folder gets another profile. It is one of the existing ones if it has the same analyzers.</summary>
        public void Toggle(AnalyzerInfo analyzer)
        {
            if (!CanToggle(analyzer)) return;
            var old = profiles.Opened!;
            var isUsed = IsUsed(analyzer);
            // Their order does not matter. The ones of another version stay in it
            var used = Analyzers.All.Where(x => x == analyzer ? !isUsed : old.Analyzers.Any(y => Analyzers.Find(y) == x)).ToArray();
            string[] ids = [.. used.Select(x => x.Id), .. old.Analyzers.Where(x => Analyzers.Find(x) is null)];
            var name = string.Join(" + ", used.Where(x => x.IsAvailable).Select(x => x.Name));
            profiles.Choose(profiles.Choices.FirstOrDefault(x => x.Analyzers.ToHashSet().SetEquals(ids)) ?? new AnalysisProfile(name, ids));
        }

        #endregion
    }
}
