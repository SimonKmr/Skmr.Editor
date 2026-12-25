using Skmr.Editor.Data.Analysis;
using Skmr.Editor.Director.Rules.Filters;

namespace Skmr.Editor.Director.Rules
{
    /// <summary>A value whose names and types are checked. It is the same for the whole video or has one value for every picture.</summary>
    internal abstract class Expression
    {
        /// <summary>Its type as written in a rule file</summary>
        public abstract string TypeName { get; }

        /// <summary>Does not depend on the picture</summary>
        public abstract bool IsFixed { get; }

        /// <returns>For one picture, null if it is unknown</returns>
        public abstract object? GetValue(VideoTracks video, int picture);
    }

    /// <summary>null always means that the value is unknown, for example the motion of the first picture</summary>
    internal abstract class Expression<T> : Expression where T : struct
    {
        public override string TypeName => TypeNames.Get<T>();

        /// <returns>One value for every picture</returns>
        public abstract IReadOnlyList<T?> Evaluate(VideoTracks video);

        public override object? GetValue(VideoTracks video, int picture) => video.GetOrAdd(this, () => Evaluate(video))[picture];
    }

    internal class FixedExpression<T>(T? value) : Expression<T> where T : struct
    {
        public T? Value => value;
        public override bool IsFixed => true;
        public override object? GetValue(VideoTracks video, int picture) => value;
        public override IReadOnlyList<T?> Evaluate(VideoTracks video) => Enumerable.Repeat(value, video.Analysis.Frames.Count).ToArray();
    }

    /// <summary>Data of the analyzer</summary>
    internal class DataExpression<T>(Func<FrameInfo, T?> read) : Expression<T> where T : struct
    {
        public override bool IsFixed => false;
        public override IReadOnlyList<T?> Evaluate(VideoTracks video) => video.Analysis.Frames.Select(read).ToArray();
    }

    /// <summary>What the user wrote down, it is 1 or 0</summary>
    internal class NoteExpression(DataInfo info) : Expression<float>
    {
        public override bool IsFixed => false;
        public override IReadOnlyList<float?> Evaluate(VideoTracks video) => video.Analysis.GetValues(info);
    }

    /// <summary>A track with a name, it is only calculated once per video</summary>
    internal class TrackExpression<T>(Expression<T> value) : Expression<T> where T : struct
    {
        public override bool IsFixed => false;
        public override IReadOnlyList<T?> Evaluate(VideoTracks video) => video.GetOrAdd(this, () => value.Evaluate(video));
    }

    internal class FilterExpression(Expression<float> input, ITrackFilter filter) : Expression<float>
    {
        public override bool IsFixed => false;

        public Expression<float> Input => input;
        public ITrackFilter Filter => filter;

        public override IReadOnlyList<float?> Evaluate(VideoTracks video) => filter.Apply(video.Pictures, input.Evaluate(video));
    }

    internal class UnaryExpression<T, TResult>(Expression<T> operand, Func<T, TResult?> calculate) : Expression<TResult> where T : struct where TResult : struct
    {
        public override bool IsFixed => false;
        public override IReadOnlyList<TResult?> Evaluate(VideoTracks video) => operand.Evaluate(video).Select(Calculate).ToArray();

        private TResult? Calculate(T? value) => value is { } x ? calculate(x) : null;

        /// <summary>Fixed values are calculated immediately</summary>
        public static Expression<TResult> Create(Expression<T> operand, Func<T, TResult?> calculate)
        {
            var result = new UnaryExpression<T, TResult>(operand, calculate);
            return operand is FixedExpression<T> x ? new FixedExpression<TResult>(result.Calculate(x.Value)) : result;
        }
    }

    /// <param name="calculate">Also receives unknown values, because false &amp;&amp; unknown is false</param>
    internal class BinaryExpression<T1, T2, TResult>(Expression<T1> left, Expression<T2> right, Func<T1?, T2?, TResult?> calculate) : Expression<TResult>
        where T1 : struct where T2 : struct where TResult : struct
    {
        public override bool IsFixed => false;
        public override IReadOnlyList<TResult?> Evaluate(VideoTracks video) => left.Evaluate(video).Zip(right.Evaluate(video), calculate).ToArray();

        /// <summary>Fixed values are calculated immediately</summary>
        public static Expression<TResult> Create(Expression<T1> left, Expression<T2> right, Func<T1?, T2?, TResult?> calculate)
        {
            return left is FixedExpression<T1> x && right is FixedExpression<T2> y
                ? new FixedExpression<TResult>(calculate(x.Value, y.Value))
                : new BinaryExpression<T1, T2, TResult>(left, right, calculate);
        }
    }

    internal static class TypeNames
    {
        public const string Integer = "i32";
        public const string Float = "f32";
        public const string Boolean = "bool";
        public const string Duration = "Duration";

        public static string Get<T>() where T : struct
        {
            if (typeof(T) == typeof(int)) return Integer;
            if (typeof(T) == typeof(float)) return Float;
            if (typeof(T) == typeof(bool)) return Boolean;
            if (typeof(T) == typeof(TimeSpan)) return Duration;
            throw new NotSupportedException(typeof(T).Name);
        }
    }
}
