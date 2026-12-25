using Skmr.Editor.Data;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.MotionGraphics.Attributes;
using Skmr.Editor.MotionGraphics.Elements;
using Skmr.Editor.MotionGraphics.Elements.Patterns;
using Skmr.Editor.MotionGraphics.Enums;
using Skmr.Editor.MotionGraphics.Structs;
using Skmr.Editor.MotionGraphics.Structs.Noise;
using Skmr.Editor.MotionGraphics.UI.Videos;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>
    /// Creates the available elements with values that make them visible in the composition.
    /// </summary>
    public static class ElementFactory
    {
        private static readonly Dictionary<string, Func<int, int, IElement>> elements = new()
        {
            [nameof(Text)] = (w, h) => new Text
            {
                SourceText = "Text",
                TextSize = h / 9f,
                Position = Vector(w / 2f, h / 2f),
                Color = Color(255, 255, 255),
                Rotation = Integer(0),
            },
            [nameof(Solid)] = (w, h) => new Solid
            {
                Position = Vector(w / 2f, h / 2f),
                Resolution = Vector(w / 2f, h / 2f),
                Color = Color(70, 110, 220),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            [nameof(Image)] = (w, h) => new Image
            {
                Position = Vector(w / 2f, h / 2f),
                Size = Vector(0, 0),
                Scale = new StaticAttribute<AFloat>(new AFloat(100)),
                Alpha = new StaticAttribute<AByte>(new AByte(255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            [nameof(Video)] = (w, h) => new Video
            {
                OpenSource = EngineVideoSource.Open,
                Position = Vector(w / 2f, h / 2f),
                Resolution = Vector(w, h),
                Alpha = new StaticAttribute<AByte>(new AByte(255)),
                Volume = new StaticAttribute<AFloat>(new AFloat(100)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            [nameof(Gradient)] = (w, h) => new Gradient
            {
                Position = Vector(0, 0),
                Resolution = Vector(w, h),
                GradientP1 = Vector(0, 0),
                GradientP2 = Vector(w, h),
                Colors = [Color(0, 106, 254), Color(0, 31, 71)],
            },
            [nameof(Line)] = (w, h) => new Line
            {
                Points = [Vector(w / 4f, h / 2f), Vector(w * 3 / 4f, h / 2f)],
                Width = new StaticAttribute<AFloat>(new AFloat(10)),
                Color = Color(255, 255, 255),
                StrokeCap = StrokeCaps.Butt,
                IsAntialias = true,
            },
            [nameof(Grid)] = (w, h) => new Grid
            {
                Position = Vector(0, 0),
                Resolution = Vector(w, h),
                Offset = Vector(0, 0),
                Color = Color(90, 90, 90),
                TileSize = Integer(60),
                StrokeWidth = Integer(1),
            },
            [nameof(Cross)] = (w, h) => new Cross
            {
                Resolution = Vector(w, h),
                Offset = Vector(0, 0),
                Color = Color(120, 120, 120),
                TileSize = Integer(60),
                CrossSize = Integer(6),
            },
            [nameof(Graphic)] = (w, h) => new Graphic(),
            [nameof(Audio)] = (w, h) => new Audio(),
            [nameof(DotMap)] = (w, h) => new DotMap
            {
                Map = new ProcedualAttribute<AMap> { Generator = x => Perlin.CreateNoiseMap(w, h, 256, x / 200) },
                Resolution = Vector(w, h),
                MinMaxSize = Vector(-7, 12),
                Spaceing = Integer(20),
                ColorMin = new RGBA(255, 32, 32, 64),
                ColorMax = new RGBA(255, 196, 116, 255),
            },
        };

        /// <summary>The ones that can be added to a motion graphic without choosing a composition</summary>
        public static IReadOnlyList<string> Names { get; } = elements.Keys.Except([nameof(Graphic), nameof(Audio)]).ToArray();

        public static IElement Create(string name, int width, int height)
        {
            if (!elements.TryGetValue(name, out var create)) throw new FormatException($"Unknown element {name}");
            return create(width, height);
        }

        private static StaticAttribute<Vec2D> Vector(float x, float y) => new(new Vec2D(x, y));
        private static StaticAttribute<RGBA> Color(byte r, byte g, byte b) => new(new RGBA(r, g, b, 255));
        private static StaticAttribute<AInt> Integer(int value) => new(new AInt(value));
    }
}
