using Skmr.Editor.MotionGraphics.Elements;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Skmr.Editor.MotionGraphics.UI.Models
{
    public abstract class PropertyModel(string name)
    {
        public string Name { get; } = name;
    }

    public class KeyframeModel
    {
        public int Frame { get; set; }
        public required double[] Value { get; set; }
        public Easing Easing { get; set; } = Easing.Linear;

        public KeyframeModel Clone() => new() { Frame = Frame, Value = [.. Value], Easing = Easing };
    }

    /// <summary>
    /// A value that is either fixed or animated with keyframes. The attribute of the element is replaced
    /// after every change, so it always shows what is edited here.
    /// </summary>
    public class AnimatedProperty : PropertyModel
    {
        private readonly Action<object> assign;
        private object attribute;

        public ValueKind Kind { get; }

        /// <summary>Used while there are no keyframes</summary>
        public double[] Value { get; private set; }

        /// <summary>Always sorted by frame</summary>
        public List<KeyframeModel> Keyframes { get; private set; } = [];

        public bool IsAnimated => Keyframes.Count > 0;

        public AnimatedProperty(string name, ValueKind kind, double[] value, Action<object> assign) : base(name)
        {
            Kind = kind;
            Value = value;
            this.assign = assign;
            attribute = kind.CreateAttribute(this);
            assign(attribute);
        }

        public double[] GetValue(int frame) => Kind.GetValue(attribute, frame);

        public KeyframeModel? GetKeyframe(int frame) => Keyframes.FirstOrDefault(x => x.Frame == frame);

        /// <summary>Changes the fixed value, or the keyframe at the frame when the property is animated.</summary>
        public void SetValue(int frame, double[] value)
        {
            value = value.Select(Kind.Coerce).ToArray();

            if (IsAnimated)
            {
                SetKeyframe(frame, value);
                return;
            }

            Value = value;
            Update();
        }

        public KeyframeModel SetKeyframe(int frame, double[] value, Easing? easing = null)
        {
            var keyframe = GetKeyframe(frame);
            if (keyframe is null)
            {
                // Continues like the segment it is added to
                var previous = Keyframes.LastOrDefault(x => x.Frame < frame);
                keyframe = new KeyframeModel { Frame = frame, Value = value, Easing = previous?.Easing ?? Easing.Linear };
                Keyframes.Add(keyframe);
            }

            keyframe.Value = value.Select(Kind.Coerce).ToArray();
            keyframe.Easing = easing ?? keyframe.Easing;
            Update();
            return keyframe;
        }

        public void RemoveKeyframes(Predicate<KeyframeModel> match)
        {
            // Without keyframes the last value stays
            var last = Keyframes.LastOrDefault();
            Keyframes.RemoveAll(match);
            if (!IsAnimated && last is not null) Value = last.Value;
            Update();
        }

        public void RemoveAnimation(int frame)
        {
            Value = GetValue(frame);
            Keyframes.Clear();
            Update();
        }

        public void Load(double[] value, IEnumerable<KeyframeModel> keyframes)
        {
            if (value.Length != Kind.Components.Length || keyframes.Any(x => x.Value.Length != value.Length))
            {
                throw new FormatException($"Wrong number of values for {Name}");
            }

            Value = value.Select(Kind.Coerce).ToArray();
            Keyframes = keyframes.ToList();
            foreach (var keyframe in Keyframes) keyframe.Value = keyframe.Value.Select(Kind.Coerce).ToArray();
            Update();
        }

        /// <summary>Has to be called after keyframes were changed directly.</summary>
        public void Update()
        {
            Keyframes = Keyframes.OrderBy(x => x.Frame).ToList();
            attribute = Kind.CreateAttribute(this);
            assign(attribute);
        }
    }

    /// <summary>A list of values that are animated independently, like the points of a line</summary>
    public class ListProperty : PropertyModel
    {
        private readonly IElement element;
        private readonly PropertyInfo info;

        public ValueKind Kind { get; }
        public List<AnimatedProperty> Items { get; } = [];

        /// <summary>Elements need at least two points or colors</summary>
        public const int MinimumCount = 2;

        public ListProperty(IElement element, PropertyInfo info, ValueKind kind) : base(info.Name)
        {
            this.element = element;
            this.info = info;
            Kind = kind;

            var attributes = info.GetValue(element) as Array;
            Resize(Math.Max(MinimumCount, attributes?.Length ?? 0));
            for (int i = 0; i < attributes?.Length; i++)
            {
                Items[i].SetValue(0, kind.GetValue(attributes.GetValue(i)!, 0));
            }
        }

        public void Resize(int count)
        {
            count = Math.Max(MinimumCount, count);

            while (Items.Count > count) Items.RemoveAt(Items.Count - 1);
            while (Items.Count < count)
            {
                var value = Items.LastOrDefault()?.GetValue(0) ?? new double[Kind.Components.Length];
                Items.Add(new AnimatedProperty($"{Name} {Items.Count + 1}", Kind, value, _ => { }));
            }

            // Afterwards every item writes to its own place in the array
            var array = Array.CreateInstance(Kind.AttributeType, count);
            for (int i = 0; i < count; i++)
            {
                var index = i;
                var old = Items[i];
                Items[i] = new AnimatedProperty(old.Name, Kind, old.Value, x => array.SetValue(x, index));
                Items[i].Load(old.Value, old.Keyframes);
            }
            info.SetValue(element, array);
        }
    }

    /// <summary>A value that can not be animated</summary>
    public class SettingProperty(IElement element, PropertyInfo info) : PropertyModel(info.Name)
    {
        public Type Type => info.PropertyType;

        public object? Value
        {
            get => info.GetValue(element);
            set => info.SetValue(element, value);
        }
    }
}
