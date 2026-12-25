using SkiaSharp;
using Skmr.Editor.Data.Colors;
using Skmr.Editor.MotionGraphics.Elements;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    /// <summary>
    /// An element together with the time range in which it is visible.
    /// </summary>
    public class Layer : IElement
    {
        private const int PreparedFrames = 30;
        private const int ReleasedFrames = 60;

        public string Type { get; }
        public string Name { get; set; }
        public IElement Element { get; }
        public IReadOnlyList<PropertyModel> Properties { get; }

        public bool IsVisible { get; set; } = true;

        /// <summary>Only used in the video</summary>
        public VideoTrack? Track { get; set; }

        /// <summary>Clips with the same number are moved, trimmed, split and deleted together, 0 for none. Only used in the video.</summary>
        public int Group { get; set; }

        /// <summary>How the previous clip fades into this one while they overlap, or how this one fades in. Only used in the video.</summary>
        public Easing Fade { get; set; } = Easing.Linear;

        /// <summary>How it fades out. While it overlaps with the next clip, that one decides.</summary>
        public Easing FadeOut { get; set; } = Easing.Linear;

        /// <summary>In frames, not used while the clip overlaps with the previous one. See <see cref="ClipTrack.GetFade"/>.</summary>
        public int FadeInLength { get; set; }

        /// <summary>In frames, not used while the clip overlaps with the next one</summary>
        public int FadeOutLength { get; set; }

        /// <summary>Neither the layer nor its track is hidden</summary>
        public bool IsShown => IsVisible && Track?.IsVisible != false;

        /// <summary>First visible frame</summary>
        public int Start { get; set; }

        /// <summary>First frame that is not visible anymore</summary>
        public int End { get; set; }

        /// <summary>Whether the timeline shows the properties</summary>
        public bool IsExpanded { get; set; } = true;

        public Layer(string type, IElement element)
        {
            Type = type;
            Name = type;
            Element = element;
            Properties = CreateProperties(element).ToArray();
        }

        public IEnumerable<AnimatedProperty> AnimatedProperties => Properties.SelectMany(x => x switch
        {
            AnimatedProperty property => [property],
            ListProperty list => list.Items,
            _ => Enumerable.Empty<AnimatedProperty>(),
        });

        /// <summary>Moves the layer together with its keyframes.</summary>
        public void Shift(int offset)
        {
            Start += offset;
            End += offset;
            foreach (var property in AnimatedProperties)
            {
                foreach (var keyframe in property.Keyframes) keyframe.Frame += offset;
                property.Update();
            }
        }

        public void DrawOn(int frame, SKCanvas canvas)
        {
            if (IsShown && frame >= Start && frame < End) Element.DrawOn(frame, canvas);
            else if (Element is IReleasable releasable)
            {
                // Opened shortly before, so that there is no gap after the previous clip. The others would only take memory.
                if (IsShown && frame < Start && frame >= Start - PreparedFrames)
                {
                    try
                    {
                        (Element as ITimedElement)?.Prepare(Start);
                    }
                    catch (Exception)
                    {
                        // Does not belong to this frame, the error comes again as soon as the element is visible
                    }
                }
                else if (!IsShown || frame < Start - ReleasedFrames || frame > End + ReleasedFrames) releasable.Release();
            }
        }

        private static IEnumerable<PropertyModel> CreateProperties(IElement element)
        {
            foreach (var info in element.GetType().GetProperties())
            {
                if (!info.CanRead || !info.CanWrite) continue;

                var type = info.PropertyType;
                if (ValueKind.FromAttributeType(type) is ValueKind kind)
                {
                    var value = kind.GetValue(info.GetValue(element)!, 0);
                    yield return new AnimatedProperty(info.Name, kind, value, x => info.SetValue(element, x));
                }
                else if (type.IsArray && ValueKind.FromAttributeType(type.GetElementType()!) is ValueKind itemKind)
                {
                    yield return new ListProperty(element, info, itemKind);
                }
                else if (IsSetting(type))
                {
                    yield return new SettingProperty(element, info);
                }
            }
        }

        private static bool IsSetting(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return type.IsEnum || type == typeof(string) || type == typeof(bool) || type == typeof(float) || type == typeof(RGBA);
        }
    }
}
