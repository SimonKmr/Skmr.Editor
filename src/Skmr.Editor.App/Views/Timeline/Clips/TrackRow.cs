using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Skmr.Editor.App.Models;
using Skmr.Editor.App.ViewModels;
using Skmr.Editor.App.Views.Timeline.Composition;
using Skmr.Editor.Material.Sound;
using Skmr.Editor.Material.ViewModels;
using Skmr.Editor.Material.Views.Timeline.Notes;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.UI.Components.Controls;
using Skmr.Editor.UI.Components.Timeline;
using Skmr.Editor.UI.Components;
using System;
using System.Globalization;
using System.Linq;

namespace Skmr.Editor.App.Views.Timeline.Clips
{
    /// <summary>A track of the video with all of its clips</summary>
    internal class TrackRow : ITimelineRow
    {
        private const double EdgeWidth = 6;
        private const double TitleHeight = 15;
        private const double HandleRadius = 4;

        // Shorter clips only have their ends
        private const double MinimumHandleDistance = 48;

        // The other pictures of a video have a distance that is a power of two of it, so that they can be used again after zooming
        private const long ShortestStep = 125;

        private readonly MainViewModel vm;
        private readonly DockPanel header;
        private readonly TextBlock name;
        private readonly Button visibility;
        private readonly Button ripple;

        public VideoTrack Track { get; }
        public double Height => GetHeight(Track);
        public Control Header => header;

        public TrackRow(MainViewModel vm, VideoTrack track)
        {
            this.vm = vm;
            Track = track;

            visibility = Palette.CreateButton(track.IsAudio ? "♪" : "●", track.IsAudio ? "Mute the track" : "Show or hide the track", () => vm.Clips.ToggleTrack(track));
            visibility.Margin = new(3, 0);
            name = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ripple = Palette.CreateButton("", "Whether the clips of this track follow with Ripple. Sounds always follow their pictures while they are in a group", () => vm.Clips.ToggleRippling(track), ClipTimelineControl.RippleIcon);
            ripple.Margin = new(3, 0);
            DockPanel.SetDock(ripple, Dock.Right);
            header = new DockPanel { Background = Brushes.Transparent, Children = { visibility, ripple, name } };
            header.PointerPressed += (_, e) =>
            {
                if (e.ClickCount == 2 && e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) Rename();
            };
            header.ContextRequested += (_, e) =>
            {
                CreateTrackMenu().Open(header);
                e.Handled = true;
            };
        }

        public static double GetHeight(VideoTrack track) => track.Kind switch { TrackKind.Video => 50, TrackKind.Audio => 44, _ => 30 };

        private ContextMenu CreateTrackMenu()
        {
            var index = vm.Clips.Tracks.ToList().IndexOf(Track);
            var count = vm.Clips.GetClips(Track).Count();
            return new ContextMenu
            {
                Items =
                {
                    ClipTimeline.CreateItem("Rename", null, true, Rename),
                    ClipTimeline.CreateItem("Move up", null, index > 0, () => vm.Clips.MoveTrack(Track, -1)),
                    ClipTimeline.CreateItem("Move down", null, index < vm.Clips.Tracks.Count - 1, () => vm.Clips.MoveTrack(Track, 1)),
                    new Separator(),
                    ClipTimeline.CreateItem(count == 0 ? "Delete track" : count == 1 ? "Delete track and its clip" : $"Delete track and its {count} clips", null, true, () => vm.Clips.DeleteTrack(Track)),
                },
            };
        }

        private void Rename()
        {
            if (!name.IsVisible) return;
            var box = new TextBox { Text = Track.Name, FontSize = 12, MinHeight = 0, Height = 22, Padding = new(3, 0), VerticalContentAlignment = VerticalAlignment.Center };
            var isCancelled = false;
            box.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                isCancelled = e.Key == Key.Escape;
                e.Handled = true;
                TopLevel.GetTopLevel(header)?.FocusManager?.ClearFocus();
            };
            box.LostFocus += (_, _) =>
            {
                header.Children.Remove(box);
                name.IsVisible = true;
                if (!isCancelled) vm.Clips.RenameTrack(Track, box.Text ?? "");
            };
            box.AttachedToVisualTree += (_, _) => { box.Focus(); box.SelectAll(); };
            name.IsVisible = false;
            header.Children.Add(box);
        }

        public void Refresh()
        {
            name.Text = Track.Name;
            name.Foreground = Track.IsVisible ? Palette.Text : Palette.DimText;
            visibility.Foreground = Track.IsVisible ? Palette.Text : Palette.Border;
            ripple.IsVisible = vm.Clips.IsRippling;
            ripple.Foreground = Track.IsRippling ? Palette.Accent : Palette.Text;
            // The color is a different one below the mouse
            ((Control)ripple.Content!).Opacity = Track.IsRippling ? 1 : 0.3;
        }

        #region Drawing

        public void Draw(DrawingContext context, Rect area, TimelineScale scale)
        {
            using var opacity = context.PushOpacity(Track.IsVisible ? 1 : 0.35);
            var selection = vm.Clips.Selection;
            var clips = vm.Clips.GetClips(Track).ToArray();
            for (int i = 0; i < clips.Length; i++)
            {
                var clip = clips[i];
                var bar = GetBar(clip, area, scale);
                var previous = i > 0 && ClipTrack.IsOverlapping(clips[i - 1], clip) ? clips[i - 1] : null;
                var isVisible = bar.Right > 0 && bar.Left < area.Width;
                var isSelected = selection.Contains(clip);
                if (isVisible)
                {
                    DrawClip(context, vm.Clips, clip, bar, area.Width, scale, isSelected);
                    DrawSingleFades(context, clip, bar, scale, previous is not null, i + 1 < clips.Length && ClipTrack.IsOverlapping(clip, clips[i + 1]));
                }
                if (previous is not null) DrawFade(context, bar.WithWidth(GetBar(previous, area, scale).Right - bar.Left), clip.Fade);
                if (isVisible && isSelected && vm.Clips.Tool == ClipTool.Edit) DrawHandles(context, clip, bar, scale);
            }
        }

        internal static Rect GetBar(Layer clip, Rect area, TimelineScale scale)
        {
            var left = scale.ToX(clip.Start);
            // The gap shows where one clip ends and the next one begins
            return new Rect(left, area.Top + 2, Math.Max(2, scale.ToX(clip.End) - left - 1), area.Height - 5);
        }

        // Two curves: one clip becomes less, the other one more
        private static void DrawFade(DrawingContext context, Rect area, Easing easing)
        {
            if (area.Width < 1) return;
            context.FillRectangle(new SolidColorBrush(Colors.Black, 0.45), area);
            var pen = new Pen(Palette.Text, 1);
            DrawCurve(context, area, easing, isFalling: true);
            DrawCurve(context, area, easing, isFalling: false);
            context.DrawRectangle(null, pen, area.Deflate(0.5));
        }

        private static void DrawCurve(DrawingContext context, Rect area, Easing easing, bool isFalling)
        {
            using var clip = context.PushClip(area);
            context.DrawGeometry(null, new Pen(Palette.Text, 1), CurveBox.CreateGeometry(area, new(easing.X1, easing.Y1), new(easing.X2, easing.Y2), easing.IsHold, isFalling: isFalling));
        }

        // Fades without another clip on this track, a sound can follow its picture
        private void DrawSingleFades(DrawingContext context, Layer clip, Rect bar, TimelineScale scale, bool isOverlappingBefore, bool isOverlappingAfter)
        {
            var (first, last) = vm.Clips.GetFade(clip);
            if (first > clip.Start && !isOverlappingBefore)
            {
                DrawSingleFade(context, bar.WithWidth(Math.Min(bar.Width, scale.ToX(first) - bar.Left)), vm.Clips.GetFadeEasing(clip, isStart: true)!, isFalling: false);
            }
            if (last < clip.End && !isOverlappingAfter)
            {
                var left = Math.Min(bar.Right, scale.ToX(last));
                DrawSingleFade(context, bar.WithX(left).WithWidth(bar.Right - left), vm.Clips.GetFadeEasing(clip, isStart: false)!, isFalling: true);
            }
        }

        // What is missing of the clip is dark
        private static void DrawSingleFade(DrawingContext context, Rect area, Easing easing, bool isFalling)
        {
            if (area.Width < 1) return;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                const int steps = 32;
                g.BeginFigure(isFalling ? area.TopRight : area.TopLeft, true);
                for (int i = 0; i <= steps; i++)
                {
                    var value = Math.Clamp(easing.GetValue(i / (double)steps), 0, 1);
                    // Along the curve, from the corner to the other end
                    if (isFalling && i == 0) g.LineTo(area.TopLeft);
                    g.LineTo(new Point(area.Left + area.Width * i / steps, isFalling ? area.Top + area.Height * value : area.Bottom - area.Height * value));
                }
                g.EndFigure(true);
            }
            context.DrawGeometry(new SolidColorBrush(Colors.Black, 0.55), null, geometry);
            DrawCurve(context, area, easing, isFalling);
        }

        // In the upper corners of the selected clip, they move with the length of the fades
        private void DrawHandles(DrawingContext context, Layer clip, Rect bar, TimelineScale scale)
        {
            foreach (var isStart in (bool[])[true, false])
            {
                if (GetHandle(clip, bar, isStart, scale) is not Point point) continue;
                context.DrawEllipse(Palette.Text, new Pen(Palette.Track, 1.5), point, HandleRadius, HandleRadius);
            }
        }

        /// <returns>null if the length of the fade can not be changed there</returns>
        private Point? GetHandle(Layer clip, Rect bar, bool isStart, TimelineScale scale)
        {
            if (bar.Width < MinimumHandleDistance || vm.Clips.HasTransition(clip, isStart)) return null;
            // They do not leave the clip, and are next to each other where both fades meet
            const double margin = HandleRadius + 2;
            var start = Math.Clamp(scale.ToX(FadeDrag.GetPosition(vm, clip, true)), bar.Left + margin, bar.Right - margin);
            var end = Math.Clamp(scale.ToX(FadeDrag.GetPosition(vm, clip, false)), bar.Left + margin, bar.Right - margin);
            if (end - start < 2 * HandleRadius)
            {
                var meeting = Math.Clamp((start + end) / 2, bar.Left + margin + HandleRadius, bar.Right - margin - HandleRadius);
                (start, end) = (meeting - HandleRadius, meeting + HandleRadius);
            }
            return new Point(isStart ? start : end, bar.Top + margin);
        }

        /// <summary>Also used for a clip that is not on a track yet.</summary>
        public static void DrawNewClip(DrawingContext context, ClipsViewModel vm, Layer clip, Rect area, TimelineScale scale)
        {
            var bar = GetBar(clip, area, scale);
            using (context.PushOpacity(0.6)) DrawClip(context, vm, clip, bar, scale.Width, scale, false);
            context.DrawRectangle(null, new Pen(Palette.Text, 1, new DashStyle([4, 3], 0)), bar.Deflate(0.5), 3, 3);
        }

        internal static void DrawClip(DrawingContext context, ClipsViewModel vm, Layer clip, Rect bar, double width, TimelineScale scale, bool isSelected)
        {
            var (fill, accent) = clip.Element switch
            {
                Graphic => (Palette.Graphic, Palette.GraphicAccent),
                Audio => (Palette.Sound, Palette.SoundAccent),
                _ => (Palette.Layer, Palette.Accent),
            };
            // The content of graphics is only the name, others would be hidden by the color
            var isFilled = isSelected && clip.Element is Graphic;
            context.DrawRectangle(isFilled ? accent : fill, null, bar, 3, 3);

            using (context.PushClip(new RoundedRect(bar, 3)))
            {
                var file = vm.GetFile(clip);
                var visible = new Rect(Math.Max(0, bar.Left), bar.Top + TitleHeight, 0, Math.Max(0, bar.Height - TitleHeight));
                visible = visible.WithWidth(Math.Max(0, Math.Min(width, bar.Right) - visible.Left));
                if (file is not null && visible.Height >= 8 && visible.Width > 0)
                {
                    if (clip.Element is Audio audio) DrawWaveform(context, file, clip, audio.AudioStart, vm, visible, scale);
                    else DrawPictures(context, vm, file, clip, bar, visible, scale);
                }

                if (bar.Width > 16)
                {
                    var text = new FormattedText(vm.GetTitle(clip).ReplaceLineEndings(" "), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10,
                        file?.Error is not null ? Palette.Error : isFilled ? Palette.Track : Palette.Text);
                    // The beginning stays visible while the clip is longer than the screen
                    var y = file is null || visible.Height < 8 ? bar.Center.Y - text.Height / 2 : bar.Top + (TitleHeight - text.Height) / 2;
                    context.DrawText(text, new Point(Math.Max(0, bar.Left) + (isSelected && bar.Left >= 0 ? 2 * HandleRadius + 6 : 5), y));
                }

                foreach (var frame in clip.AnimatedProperties.SelectMany(x => x.Keyframes).Select(x => x.Frame).Distinct())
                {
                    context.DrawEllipse(Palette.Text, null, new Point(scale.ToX(frame), bar.Bottom - 4), 2, 2);
                }
                DrawMarkers(context, vm, clip, bar, width, scale);
            }
            if (isSelected && !isFilled) context.DrawRectangle(null, new Pen(accent, 2), bar.Deflate(1), 2, 2);
        }

        // Below the title, the names as far as there is space until the next one
        private static void DrawMarkers(DrawingContext context, ClipsViewModel vm, Layer clip, Rect bar, double width, TimelineScale scale)
        {
            var markers = vm.GetMarkers(clip).ToArray();
            for (int i = 0; i < markers.Length; i++)
            {
                var x = Math.Round(scale.ToX(markers[i].Frame)) + 0.5;
                if (x > width) break;
                var end = Math.Min(bar.Right, i + 1 < markers.Length ? scale.ToX(markers[i + 1].Frame) : double.MaxValue) - 2;
                if (end < 0) continue;
                var color = NoteColors.Get(markers[i].Note.Color);
                var top = bar.Top + TitleHeight;
                context.DrawLine(new Pen(color), new Point(x, bar.Top), new Point(x, bar.Bottom));
                var left = x + MarkerFlag.Width + 3;
                if (end - left > 12)
                {
                    var text = new FormattedText(markers[i].Note.Name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, color)
                    {
                        MaxTextWidth = end - left - 3,
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis,
                    };
                    context.FillRectangle(new SolidColorBrush(Colors.Black, 0.6), new Rect(x, top, left - x + text.Width + 3, text.Height));
                    context.DrawText(text, new Point(left, top));
                }
                MarkerFlag.Draw(context, new Point(x, top + 2), color);
            }
        }

        private static void DrawPictures(DrawingContext context, ClipsViewModel vm, MediaFile file, Layer clip, Rect bar, Rect visible, TimelineScale scale)
        {
            if (file.Picture is not { } first) return;
            var width = Math.Max(4, first.Size.Width / first.Size.Height * visible.Height);
            var millisecondsPerPixel = 1000 / (scale.PixelsPerFrame * vm.FramesPerSecond);
            var step = ShortestStep;
            while (step * 2 <= width * millisecondsPerPixel) step *= 2;

            // They begin at the start of the file, so that they do not move while the clip is trimmed
            var begin = clip.Element is Video video ? bar.Left - video.VideoStart * 1000 / millisecondsPerPixel : bar.Left;
            for (var i = (long)Math.Max(0, Math.Floor((visible.Left - begin) / width)); begin + i * width < visible.Right; i++)
            {
                var time = (long)(i * width * millisecondsPerPixel);
                var picture = clip.Element is Video ? vm.GetFrame(file, time, step) : first;
                if (picture is not null) context.DrawImage(picture, new Rect(begin + i * width, visible.Top, width, visible.Height));
            }
        }

        private static void DrawWaveform(DrawingContext context, MediaFile file, Layer clip, float start, ClipsViewModel vm, Rect visible, TimelineScale scale)
        {
            if (vm.GetWaveform(file) is not Waveform waveform) return;
            var partsPerFrame = Waveform.PartsPerSecond / (double)vm.FramesPerSecond;
            int GetPart(double x) => (int)Math.Floor(start * Waveform.PartsPerSecond + (scale.ToFrame(x) - clip.Start) * partsPerFrame);

            var middle = visible.Center.Y;
            var height = visible.Height / 2 - 1;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                for (var x = Math.Floor(visible.Left); x < visible.Right; x++)
                {
                    var first = GetPart(x);
                    var (low, high) = waveform.GetRange(first, Math.Max(first + 1, GetPart(x + 1)));
                    g.BeginFigure(new Point(x + 0.5, middle - Math.Min(1, high) * height - 0.5), false);
                    g.LineTo(new Point(x + 0.5, middle - Math.Max(-1, low) * height + 0.5));
                    g.EndFigure(false);
                }
            }
            context.DrawGeometry(null, new Pen(Palette.SoundAccent), geometry);
        }

        #endregion

        #region Mouse

        private (Layer Clip, LayerPart Part)? Find(TimelinePointer pointer)
        {
            var x = pointer.Point.X;
            (Layer Clip, LayerPart Part)? result = null;
            foreach (var clip in vm.Clips.GetClips(Track))
            {
                var bar = GetBar(clip, new Rect(0, 0, 0, Height), pointer.Scale);
                // Without the gap
                if (x < bar.Left || x >= bar.Right + 1) continue;
                var edge = Math.Min(EdgeWidth, bar.Width / 4);
                var part = x <= bar.Left + edge ? LayerPart.Start : x >= bar.Right - edge ? LayerPart.End : LayerPart.Whole;
                // Where clips fade, the end of the first one is more important than the middle of the second one, which is in front otherwise
                if (result is null || part != LayerPart.Whole || result.Value.Part == LayerPart.Whole) result = (clip, part);
            }
            return result;
        }

        // Only where a handle is visible
        private (Layer Clip, bool IsStart)? FindHandle(TimelinePointer pointer)
        {
            (Layer Clip, bool IsStart)? result = null;
            var nearest = HandleRadius + 2;
            foreach (var clip in vm.Clips.GetClips(Track).Where(vm.Clips.Selection.Contains))
            {
                var bar = GetBar(clip, new Rect(0, 0, 0, Height), pointer.Scale);
                foreach (var isStart in (bool[])[true, false])
                {
                    if (GetHandle(clip, bar, isStart, pointer.Scale) is not Point point) continue;
                    var distance = pointer.RowPoint - point;
                    if (Math.Abs(distance.X) > nearest || distance.Y > HandleRadius + 2) continue;
                    nearest = Math.Abs(distance.X);
                    result = (clip, isStart);
                }
            }
            return result;
        }

        public StandardCursorType? GetCursor(TimelinePointer pointer) => vm.Clips.Tool == ClipTool.Select ? null : FindHandle(pointer) is not null ? StandardCursorType.Hand : Find(pointer)?.Part is LayerPart.Start or LayerPart.End ? StandardCursorType.SizeWestEast : null;

        public ITimelineDrag? Press(TimelinePointer pointer)
        {
            const KeyModifiers adding = KeyModifiers.Control | KeyModifiers.Meta;
            // The timeline selects, but a motion graphic can still be opened
            if (vm.Clips.Tool == ClipTool.Select && (pointer.ClickCount != 2 || pointer.IsAdding || Find(pointer)?.Clip.Element is not Graphic)) return null;
            if (FindHandle(pointer) is var (faded, isStart) && (pointer.Modifiers & adding) == 0 && (pointer.ClickCount != 2 || faded.Element is not Graphic))
            {
                vm.Clips.Select(faded);
                return new FadeDrag(vm, faded, isStart, pointer);
            }
            if (Find(pointer) is not var (clip, part)) return null;
            // Shift is for snapping
            if ((pointer.Modifiers & adding) != 0)
            {
                vm.Clips.Select(clip, isAdding: true);
                return new NoDrag();
            }
            vm.Clips.Select(clip);
            if (pointer.ClickCount == 2 && clip.Element is Graphic graphic)
            {
                vm.EditGraphic(graphic);
                // Otherwise the timeline would move the playhead
                return new NoDrag();
            }
            return new ClipDrag(vm, clip, part, pointer);
        }

        private class NoDrag : ITimelineDrag
        {
            public void Move(TimelinePointer pointer) { }
            public void Complete(KeyModifiers modifiers) { }
            public void Cancel() { }
        }

        public ContextMenu? CreateMenu(TimelinePointer pointer)
        {
            if (Find(pointer) is not var (clip, _)) return null;
            vm.Clips.Select(clip);
            var menu = new ContextMenu
            {
                Items =
                {
                    ClipTimeline.CreateItem("Split at playhead", "S", vm.Clips.CanSplit, vm.Clips.Split),
                    ClipTimeline.CreateItem("Duplicate", "Ctrl+D", true, vm.Clips.Duplicate),
                    ClipTimeline.CreateItem("Group", "Ctrl+G", vm.Clips.CanGroup, vm.Clips.Group),
                    ClipTimeline.CreateItem("Ungroup", "Ctrl+Shift+G", vm.Clips.CanUngroup, vm.Clips.Ungroup),
                    ClipTimeline.CreateItem("Delete", "Delete", true, vm.Clips.Delete),
                },
            };
            if (clip.Element is Graphic graphic)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(ClipTimeline.CreateItem("Edit in Motion Graphics", null, true, () => vm.EditGraphic(graphic)));
            }
            return menu;
        }

        #endregion
    }
}
