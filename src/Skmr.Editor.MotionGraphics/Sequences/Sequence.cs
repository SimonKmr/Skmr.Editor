using SkiaSharp;
using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.Data.Interfaces;
using Skmr.Editor.MotionGraphics.Elements;
using System.Collections;

namespace Skmr.Editor.MotionGraphics.Sequences
{
    public class Sequence : ISequence, IRenderable<RGBA>
    {
        private List<IElement> _elements { get; } = new List<IElement>();
        public readonly int Height;
        public readonly int Width;
        public int StartFrame { get; set; }
        public int EndFrame { get; set; }

        public Sequence(int width, int height)
        {
            this.Width = width;
            this.Height = height;
        }

        public Frame<RGBA> GetFrame(int frame)
        {
            var info = new SKImageInfo(this.Width, this.Height);
            using var surface = SKSurface.Create(info);
            using var canvas = surface.Canvas;
            DrawOn(frame, canvas);

            using var image = surface.Snapshot();

            // Without a reference the garbage collector could release it while its pixels are read
            using var bitmap = SKBitmap.FromImage(image);
            var pixels = bitmap.Pixels
                .Select(x => new RGBA(x.Red, x.Green, x.Blue, x.Alpha)).ToArray();

            return new Frame<RGBA>(Width, Height, pixels);
        }

        /// <summary>
        /// Draws the frame directly on an existing canvas, which avoids copying the pixels like <see cref="GetFrame"/>.
        /// </summary>
        public void DrawOn(int frame, SKCanvas canvas)
        {
            canvas.Clear();

            foreach (var element in _elements)
            {
                element.DrawOn(frame, canvas);
            }
        }

        #region List Interface

        public IEnumerator<IElement> GetEnumerator()
                => _elements.GetEnumerator();

        public void Add(IElement item)
            => _elements.Add(item);

        public void Clear()
            => _elements.Clear();

        public bool Contains(IElement item)
            => _elements.Contains(item);

        public void CopyTo(IElement[] array, int arrayIndex)
            => _elements.CopyTo(array, arrayIndex);

        public bool Remove(IElement item)
            => _elements.Remove(item);

        public int Count { get => _elements.Count; }
        public bool IsReadOnly { get => false; }
        public int IndexOf(IElement item)
            => _elements.IndexOf(item);

        public void Insert(int index, IElement item)
            => _elements.Insert(index, item);

        public void RemoveAt(int index)
            => _elements.RemoveAt(index);

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        public IElement this[int index]
        {
            get => _elements[index];
            set => _elements[index] = value;
        }
        #endregion


    }
}