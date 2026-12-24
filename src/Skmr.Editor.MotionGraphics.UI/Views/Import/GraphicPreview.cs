using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;
using Skmr.Editor.MotionGraphics.UI.Models;
using Skmr.Editor.UI.Components;
using Skmr.Editor.UI.Components.Controls;
using System;
using System.Diagnostics;

namespace Skmr.Editor.MotionGraphics.UI.Views.Import
{
    /// <summary>A small preview of a template with its content, which can be played.</summary>
    internal class GraphicPreview : UserControl
    {
        private const int PreviewWidth = 640;

        private readonly Project project;
        private readonly Composition template;
        private readonly TemplateContent content;
        private readonly SkiaImage image = new();
        private readonly Button play;
        private readonly Stopwatch stopwatch = new();
        private readonly DispatcherTimer timer;
        private int frame;

        public GraphicPreview(Project project, Composition template, TemplateContent content)
        {
            this.project = project;
            this.template = template;
            this.content = content;

            // The middle, because most graphics are not complete at the beginning
            frame = template.Length / 2;
            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) => Advance());
            timer.Stop();
            play = Palette.CreateButton("▶ Play", null, Toggle);
            play.Background = Palette.Item;
            play.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            image.DrawRequested += Draw;

            Content = new StackPanel
            {
                Spacing = 6,
                Children = { new Border { Background = Brushes.Black, Child = image }, play },
            };
            image.RequestDraw();
            DetachedFromVisualTree += (_, _) => Stop();
        }

        private void Toggle()
        {
            if (timer.IsEnabled)
            {
                Stop();
                return;
            }
            stopwatch.Restart();
            timer.Start();
            play.Content = "■ Stop";
        }

        private void Stop()
        {
            timer.Stop();
            play.Content = "▶ Play";
            frame = template.Length / 2;
            image.RequestDraw();
        }

        private void Advance()
        {
            frame = (int)(stopwatch.Elapsed.TotalSeconds * project.Fps);
            if (frame >= template.Length) Stop();
            else image.RequestDraw();
        }

        private void Draw()
        {
            var scale = Math.Min(1, PreviewWidth / (float)project.Width);
            var size = new PixelSize(Math.Max(1, (int)(project.Width * scale)), Math.Max(1, (int)(project.Height * scale)));
            try
            {
                image.Draw(size, canvas =>
                {
                    canvas.Clear(SKColors.Black);
                    canvas.Scale(scale);
                    // A sequence clears its picture with the color of the background, which is transparent
                    project.CreateSequence(template, content).DrawOn(frame, canvas);
                    canvas.DrawColor(SKColors.Black, SKBlendMode.DstOver);
                });
                ToolTip.SetTip(image, null);
            }
            catch (Exception e)
            {
                ToolTip.SetTip(image, e.Message);
            }
        }
    }
}
