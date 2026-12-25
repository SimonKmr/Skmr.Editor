using SkiaSharp;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.UI.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skmr.Editor.MotionGraphics.UI.Rendering
{
    /// <summary>
    /// Renders the missing frames of the video in the background, begins at the playhead. Works with a copy of the project,
    /// so another one is needed after the project was changed.
    /// </summary>
    internal sealed class FrameRenderer
    {
        // Larger pictures would take longer to load than to draw
        private const double MaximumPixels = 1920 * 1080;
        private const int Quality = 92;

        private readonly string project;
        private readonly IReadOnlyList<FrameRange> ranges;
        private readonly FrameStore store;
        private readonly HashSet<UInt128> failed = [];
        private readonly HashSet<UInt128> states;
        // Drawn, but not stored yet
        private readonly ConcurrentDictionary<int, bool> pending = [];
        private volatile int position;
        private volatile bool isCancelled;
        private volatile bool isDone;
        private volatile bool isFull;
        private volatile string? error;

        /// <summary>The playhead</summary>
        public int Position { set => position = value; }

        public bool IsDone => isDone;

        /// <summary>It is done, although frames are still missing</summary>
        public bool IsFull => isFull;

        /// <summary>Why the frames can not be stored, null without errors</summary>
        public string? Error => error;

        /// <param name="project">Saved, because it is loaded in the background</param>
        public FrameRenderer(string project, IReadOnlyList<FrameRange> ranges, FrameStore store, int position)
        {
            this.project = project;
            this.ranges = ranges;
            this.store = store;
            this.position = position;
            states = ranges.Select(x => x.State).OfType<UInt128>().ToHashSet();
            // The editor and the sound come first
            new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Frame renderer" }.Start();
        }

        public void Cancel() => isCancelled = true;

        private void Run()
        {
            try
            {
                if (FindNext() is not null) Render(Project.Load(project));
            }
            catch (Exception e)
            {
                error = e.Message;
            }
            isDone = true;
        }

        private void Render(Project project)
        {
            var scale = (float)Math.Min(1, Math.Sqrt(MaximumPixels / ((double)project.Width * project.Height)));
            var info = new SKImageInfo(Math.Max(1, (int)(project.Width * scale)), Math.Max(1, (int)(project.Height * scale)), SKColorType.Bgra8888, SKAlphaType.Premul);
            var sequence = project.CreateSequence();

            // Compressing takes longer than drawing, but unlike that it can be done for several frames at once
            var surfaces = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount / 2, 1, 4)).Select(_ => SKSurface.Create(info)).ToArray();
            var tasks = surfaces.Select(_ => Task.CompletedTask).ToArray();
            foreach (var surface in surfaces) surface.Canvas.Scale(info.Width / (float)project.Width, info.Height / (float)project.Height);
            try
            {
                while (!isCancelled && !isFull && FindNext() is var (frame, state))
                {
                    var i = Task.WaitAny(tasks);
                    // Reports errors
                    tasks[i].GetAwaiter().GetResult();
                    var surface = surfaces[i];
                    var count = surface.Canvas.SaveCount;
                    try
                    {
                        sequence.DrawOn(frame, surface.Canvas);
                    }
                    catch (Exception)
                    {
                        // A missing video for example, the preview shows the reason. The next frames would have the same problem.
                        failed.Add(state);
                        // The error can come from the middle of a fade
                        surface.Canvas.RestoreToCount(count);
                        continue;
                    }
                    surface.Canvas.DrawColor(SKColors.Black, SKBlendMode.DstOver);
                    surface.Canvas.Flush();
                    pending[frame] = true;
                    tasks[i] = Task.Run(() => Store(frame, state, surface));
                }
                Task.WaitAll(tasks);
            }
            finally
            {
                // The surfaces are still used until then, also after an error
                Task.WhenAll(tasks).ContinueWith(_ => { }).Wait();
                foreach (var surface in surfaces) surface.Dispose();
                foreach (var element in project.Layers.Select(x => x.Element).OfType<IReleasable>()) element.Release();
            }
        }

        private void Store(int frame, UInt128 state, SKSurface surface)
        {
            using var pixels = surface.PeekPixels();
            using var data = pixels.Encode(new SKJpegEncoderOptions(Quality, SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore))
                ?? throw new IOException("The frame can not be compressed");
            // It stops at the frames that are further away, a new one begins when the playhead moves
            if (!store.Write(frame, state, data.AsSpan(), GetDistance)) isFull = true;
            pending.TryRemove(frame, out _);
        }

        private (int Frame, UInt128 State)? FindNext()
        {
            var start = position;
            return Find(start, int.MaxValue) ?? Find(0, start);
        }

        private (int Frame, UInt128 State)? Find(int start, int end)
        {
            foreach (var range in ranges)
            {
                if (range.State is not UInt128 state || failed.Contains(state)) continue;
                for (int frame = Math.Max(start, range.Start); frame < Math.Min(end, range.End); frame++)
                {
                    if (!store.Contains(frame, state) && !pending.ContainsKey(frame)) return (frame, state);
                }
            }
            return null;
        }

        // In the order in which the frames are rendered, outdated ones are never needed
        private long GetDistance(int frame, UInt128 state)
            => !states.Contains(state) ? long.MaxValue : frame >= position ? frame - position : (long)int.MaxValue + frame;
    }
}
